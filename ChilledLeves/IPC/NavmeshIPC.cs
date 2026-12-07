using ECommons.EzIpcManager;
using Dalamud.Plugin.Ipc.Exceptions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;

#nullable disable
namespace ChilledLeves.IPC;

public class NavmeshIPC
{
    public const string Name = "vnavmesh";
    public const string Owner = "ChilledLeves";
    // 這裡絕對不能指國際服的外掛庫：那裡的 vnavmesh 內部名與台服版完全相同，
    // 加進去會把 API15 的版本裝進台服環境並撞同一個已安裝鍵。一律指本艦隊的 feed。
    public const string Repo = "https://raw.githubusercontent.com/ffxiv-tc-port/DalamudPluginsTC/main/repo.json";
    public NavmeshIPC()
    {
        EzIPC.Init(this, Name, SafeWrapper.AnyException);
        routing = new VnavOwnedRouting(
            owner: Owner,
            pathfindAndMoveToOwned: (dest, fly, owner) => OwnedCall("SimpleMove.PathfindAndMoveToOwned", () => (PathfindAndMoveToOwned ?? throw new IpcNotReadyError("vnavmesh.SimpleMove.PathfindAndMoveToOwned"))(dest, fly, owner)),
            pathfindAndMoveToLegacy: (dest, fly) => PathfindAndMoveTo(dest, fly),
            stopIfOwner: owner => OwnedCall("Path.StopIfOwner", () => (StopIfOwner ?? throw new IpcNotReadyError("vnavmesh.Path.StopIfOwner"))(owner)),
            legacyPathfindInProgress: () => PathfindInProgress(),
            legacyIsRunning: () => IsRunning(),
            legacyNumQueued: () => PathfindNumQueued(),
            legacyCancelAll: () => PathfindCancelAll(),
            legacyStop: () => Stop(),
            providerLoaded: () => Svc.PluginInterface.InstalledPlugins.Any(p => p.InternalName == Name && p.IsLoaded),
            logInfo: message => Svc.Log.Information(message),
            nowMs: () => Environment.TickCount64);
    }
    // 即時讀 IsLoaded，不走 ECommons 的 HasPlugin（ignoreCache＝每次用反射掃全部已安裝插件）。
    public static bool Installed => Svc.PluginInterface.InstalledPlugins.Any(p => p.InternalName == Name && p.IsLoaded);

    // 視窗每幀查好幾次：「有沒有載入」每秒更新一次就夠，IsReady 照舊每次問。
    private long installedCheckedAt = long.MinValue / 2;
    private bool installedCached;

    public bool Ready
    {
        get
        {
            try
            {
                var now = Environment.TickCount64;
                if (now - installedCheckedAt >= 1000)
                {
                    installedCached = Installed;
                    installedCheckedAt = now;
                }
                return installedCached && IsReady();
            }
            catch
            {
                return false;
            }
        }
    }

    [EzIPC("Nav.%m")] public readonly Func<bool> IsReady;

    [EzIPC("SimpleMove.%m")] public readonly Func<Vector3, bool, bool> PathfindAndMoveTo;
    [EzIPC("SimpleMove.%m")] public readonly Func<bool> PathfindInProgress;
    // 取消還在算的尋路（SimpleMove 算完才開始走，算的期間只送 Path.Stop 停不住）。舊版沒有這個端點時由 SafeWrapper 吞掉。
    [EzIPC("Nav.%m")] public readonly Action PathfindCancelAll;
    // SafeWrapper 下端點不存在時回 0＝退回改前「自己送的還在算就取消」。
    [EzIPC("Nav.%m")] public readonly Func<int> PathfindNumQueued;

    // 帶擁有者的端點（vnavmesh a5220d3 起）。🔴 刻意 SafeWrapper.None：舊版沒有這幾支時要拿到 IpcError 才知道該退回舊端點，
    //    AnyException 會把它吞成 false，與「提供端回 false」分不出來。
    [EzIPC("SimpleMove.PathfindAndMoveToOwned", wrapper: SafeWrapper.None)] private readonly Func<Vector3, bool, string, bool> PathfindAndMoveToOwned;
    [EzIPC("Path.StopIfOwner", wrapper: SafeWrapper.None)] private readonly Func<string, bool> StopIfOwner;

    /// <summary>ChilledLeves 自己送出的移動。只在框架執行緒讀寫。</summary>
    private readonly VnavOwnedRouting routing;

    private long ownedFaultLoggedAt = -10_000;

    // IpcError 照樣往上給 VnavOwnedRouting 判退回；vnavmesh 那一側自己擲的例外比照其他端點的 AnyException 當成 false（10 秒最多記一行）。
    private bool OwnedCall(string endpoint, Func<bool> call)
    {
        try
        {
            return call();
        }
        catch (Exception e) when (e is not IpcError)
        {
            var now = Environment.TickCount64;
            if (now - ownedFaultLoggedAt >= 10_000)
            {
                ownedFaultLoggedAt = now;
                var inner = e.InnerException ?? e;
                Svc.Log.Information($"[ChilledLeves] vnavmesh.{endpoint} 自己擲了例外，這次當成沒有成功：{inner.GetType().Name}: {inner.Message}");
            }
            return false;
        }
    }

    /// <summary>送出移動（帶擁有者版優先，舊版 vnavmesh 退回 <see cref="PathfindAndMoveTo"/>）。</summary>
    internal bool PathfindAndMoveToOwn(Vector3 destination, bool fly) => routing.PathfindAndMoveTo(destination, fly);

    /// <summary>每幀呼叫：舊端點送的那一筆走完就放手。沒送過時不做任何 IPC。</summary>
    internal void ObserveOwn() => routing.Observe();

    /// <summary>只停 ChilledLeves 自己送出的移動；別人的路線或尋路不碰。流程自己停手時用。</summary>
    internal VnavOwnedRouting.StopResult StopOwn() => routing.StopOwn();

    private Dalamud.Plugin.Ipc.ICallGateSubscriber<string, int> noProgressMsOwned;

    /// <summary>
    /// ChilledLeves 自己的路徑距上次前進超過 1 碼的毫秒數；vnav 認定可以不動、不是我們的路徑、讀不到都回 0。只在框架執行緒呼叫。
    /// 刻意不經 EzIPC：舊版 vnav 沒這支時在這裡接住當 0（＝改動前的行為），不讓例外往外冒。
    /// </summary>
    internal int NoProgressMsOwn()
    {
        try
        {
            noProgressMsOwned ??= Svc.PluginInterface.GetIpcSubscriber<string, int>("vnavmesh.Path.NoProgressMsOwned");
            return noProgressMsOwned.InvokeFunc(Owner);
        }
        catch (IpcError)
        {
            return 0;
        }
        catch (System.Reflection.TargetInvocationException)
        {
            return 0;
        }
    }

    [EzIPC("Path.%m")] public readonly Action Stop;
    // 🔑 GetAlignCamera 是 AlignCameraManager 拍快照用的——沒有 getter 就只能單向寫、永不還原。
    [EzIPC("Path.%m")] public readonly Func<bool> GetAlignCamera;
    [EzIPC("Path.%m")] public readonly Action<bool> SetAlignCamera;
    [EzIPC("Path.%m")] public readonly Func<bool> IsRunning;

}
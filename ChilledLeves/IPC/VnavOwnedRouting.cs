using Dalamud.Plugin.Ipc.Exceptions;
using System;
using System.Numerics;

namespace ChilledLeves.IPC;

// 本檔契約：只在框架執行緒呼叫（狀態不加鎖）；端點全部以委派注入，本身不碰 Svc。
// 帶擁有者端點可用就送／停都走它，Path.StopIfOwner 只停自己送的；擲 IpcError（舊版 vnavmesh、端點沒註冊、型別對不上）
// 就退回舊端點，RetryAfterMs 內不再試，退回時寫一行 Information（每次載入一次）。
// 舊端點送的路線沒有擁有者：只在「自己送過、從那之後一直看到在算或在走」時才全域停；問不到 vnavmesh 一律不動手。
// 沒送過時 Observe／StopOwn 不做任何 IPC。
internal sealed class VnavOwnedRouting
{
    internal const long RetryAfterMs = 30_000;

    /// <summary>舊端點送出後超過這麼久還在「算路」就不再當成自己的。</summary>
    internal const long MaxComputeMs = 30_000;

    internal enum StopKind
    {
        NothingIssued,
        OwnedStopped,
        OwnedNothing,
        LegacyStopped,
        LegacyIdle,
        LegacyUnreachable,
    }

    internal readonly record struct StopResult(StopKind Kind, string Why)
    {
        internal bool HadIssued => Kind != StopKind.NothingIssued;
    }

    private readonly string owner;
    private readonly Func<Vector3, bool, string, bool> pathfindAndMoveToOwned;
    private readonly Func<Vector3, bool, bool> pathfindAndMoveToLegacy;
    private readonly Func<string, bool> stopIfOwner;
    private readonly Func<bool> legacyPathfindInProgress;
    private readonly Func<bool> legacyIsRunning;
    private readonly Func<int> legacyNumQueued;
    private readonly Action legacyCancelAll;
    private readonly Action legacyStop;
    private readonly Func<bool> providerLoaded;
    private readonly Action<string> logInfo;
    private readonly Func<long> nowMs;

    private bool ownedUnavailable;
    private long retryAtMs;
    private bool fallbackLogged;
    private bool issued;
    private bool lastSendLegacy;
    private long issuedAtMs;

    internal VnavOwnedRouting(
        string owner,
        Func<Vector3, bool, string, bool> pathfindAndMoveToOwned,
        Func<Vector3, bool, bool> pathfindAndMoveToLegacy,
        Func<string, bool> stopIfOwner,
        Func<bool> legacyPathfindInProgress,
        Func<bool> legacyIsRunning,
        Func<int> legacyNumQueued,
        Action legacyCancelAll,
        Action legacyStop,
        Func<bool> providerLoaded,
        Action<string> logInfo,
        Func<long> nowMs)
    {
        this.owner = owner;
        this.pathfindAndMoveToOwned = pathfindAndMoveToOwned;
        this.pathfindAndMoveToLegacy = pathfindAndMoveToLegacy;
        this.stopIfOwner = stopIfOwner;
        this.legacyPathfindInProgress = legacyPathfindInProgress;
        this.legacyIsRunning = legacyIsRunning;
        this.legacyNumQueued = legacyNumQueued;
        this.legacyCancelAll = legacyCancelAll;
        this.legacyStop = legacyStop;
        this.providerLoaded = providerLoaded;
        this.logInfo = logInfo;
        this.nowMs = nowMs;
    }

    internal bool HasIssued => issued;
    internal bool OwnedUnavailable => ownedUnavailable;
    internal bool LastSendLegacy => lastSendLegacy;

    /// <summary>SimpleMove.PathfindAndMoveTo（帶擁有者版優先）。提供端自己擲的例外（非 IpcError）照樣往上冒。</summary>
    internal bool PathfindAndMoveTo(Vector3 dest, bool fly)
    {
        issued = true;
        issuedAtMs = nowMs();
        if (TryOwned())
        {
            try
            {
                var started = pathfindAndMoveToOwned(dest, fly, owner);
                lastSendLegacy = false;
                return started;
            }
            catch (IpcError ex)
            {
                MarkUnavailable("SimpleMove.PathfindAndMoveToOwned", ex);
            }
        }

        lastSendLegacy = true;
        return pathfindAndMoveToLegacy(dest, fly);
    }

    /// <summary>每幀呼叫：舊端點送的那一筆看到「沒在算也沒在走」就放手。帶擁有者送的不必看（提供端認擁有者）。</summary>
    internal void Observe()
    {
        if (!issued || !lastSendLegacy)
            return;
        try
        {
            if (!legacyPathfindInProgress() && !legacyIsRunning())
                issued = false;
        }
        catch (Exception)
        {
            issued = false;
        }
    }

    /// <summary>停自己送的移動（含排隊／算路中的那一筆），別人的不碰。這次決定不論結果都結案。</summary>
    internal StopResult StopOwn()
    {
        if (!issued)
            return new(StopKind.NothingIssued, "沒有自己發起的移動");
        issued = false;

        if (!lastSendLegacy && TryOwned())
        {
            try
            {
                return stopIfOwner(owner)
                    ? new(StopKind.OwnedStopped, "已停自己的移動")
                    : new(StopKind.OwnedNothing, "自己的移動已經結束或被別人換掉，不停");
            }
            catch (IpcError ex)
            {
                MarkUnavailable("Path.StopIfOwner", ex);
            }
        }

        try
        {
            // 舊端點沒有逐筆取消：算路階段只有「只剩這一筆」而且還在合理時間內才全域取消。
            var computing = legacyPathfindInProgress();
            var cancel = computing && legacyNumQueued() == 0 && nowMs() - issuedAtMs <= MaxComputeMs;
            var running = legacyIsRunning();
            if (cancel)
                legacyCancelAll();
            if (running)
                legacyStop();
            return cancel || running
                ? new(StopKind.LegacyStopped, $"舊版 vnavmesh：已全域停止（取消算路={cancel}、停止路徑={running}）")
                : new(StopKind.LegacyIdle, "舊版 vnavmesh：沒有在算或在走，不停");
        }
        catch (Exception)
        {
            return new(StopKind.LegacyUnreachable, "問不到 vnavmesh，不動手");
        }
    }

    private bool TryOwned()
    {
        if (!ownedUnavailable)
            return true;
        if (nowMs() < retryAtMs)
            return false;
        ownedUnavailable = false;
        return true;
    }

    private void MarkUnavailable(string endpoint, IpcError ex)
    {
        ownedUnavailable = true;
        retryAtMs = nowMs() + RetryAfterMs;
        // vnavmesh 根本沒載入時舊端點也一樣失敗，這行說的「舊版」不成立，留到它載入後再記。
        if (fallbackLogged || !providerLoaded())
            return;
        fallbackLogged = true;
        logInfo($"[vnavmesh] 這版 vnavmesh 沒有帶擁有者的導航端點（vnavmesh.{endpoint}：{ex.GetType().Name}），{owner} 改用舊端點：自己停手時若別的插件的導航剛好在走，會一起停。更新 vnavmesh 後會自動改回只停自己的。（每次載入只記這一行）");
    }
}

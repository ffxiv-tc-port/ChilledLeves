using Dalamud.Plugin.Ipc;
using ECommons.EzIpcManager;

namespace ChilledLeves.IPC;

#nullable disable
public class PandoraIPC
{
    public const string Name = "PandorasBox";

    // 與 EzIPC 包裝裡的訂閱者一起取得、指向同一個通道：HasFunction 為假，正是對應方法會擲 IpcNotReadyError 的情況。
    private readonly ICallGateSubscriber<string, bool?> featureEnabledGate;
    private readonly ICallGateSubscriber<string, string, bool?> configEnabledGate;

    public PandoraIPC()
    {
        EzIPC.Init(this, Name, SafeWrapper.AnyException);
        featureEnabledGate = Svc.PluginInterface.GetIpcSubscriber<string, bool?>($"{Name}.{nameof(GetFeatureEnabled)}");
        configEnabledGate = Svc.PluginInterface.GetIpcSubscriber<string, string, bool?>($"{Name}.{nameof(GetConfigEnabled)}");
    }

    // 沒有提供端時包裝會擲例外再吞成 null；先判就省掉每幀的例外，回傳值相同。
    public bool? GetFeatureEnabledIfReady(string feature)
        => featureEnabledGate.HasFunction ? GetFeatureEnabled(feature) : null;

    public bool? GetConfigEnabledIfReady(string feature, string config)
        => configEnabledGate.HasFunction ? GetConfigEnabled(feature, config) : null;

    public bool Installed => HasPlugin(Name);

    [EzIPC] public readonly Func<string, bool?> GetFeatureEnabled;
    [EzIPC] public readonly Func<string, string, bool?> GetConfigEnabled;
    [EzIPC] public readonly Action<string, bool?> SetFeatureEnabled;
    [EzIPC] public readonly Action<string, int> PauseFeature;
}

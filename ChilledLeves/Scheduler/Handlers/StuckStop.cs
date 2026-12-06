using ECommons.Automation.NeoTaskManager;

namespace ChilledLeves.Scheduler.Handlers;

/// <summary>
/// 主佇列預設設定（20 秒、逾時清佇列）的步驟：同一步驟在同一張理符上連續逾時 <see cref="RepeatLimit"/> 次，
/// 或任務自己判定做不下去（<see cref="Request"/>），就在下一次 <see cref="ProcessPending"/> 自停並在聊天欄說明一次。
/// </summary>
/// <remarks>只在框架執行緒使用。事件與任務裡只記下原因、不 Abort（理由同 <see cref="StepTimeoutStop"/>）。
/// 帶自己設定的步驟不算：<c>DConfig</c> 由 <see cref="StepTimeoutStop"/> 收，移動那種 10 分鐘不清佇列的本來就不會重排。</remarks>
internal static class StuckStop
{
    internal const int RepeatLimit = 3;

    private static string? lastStep;
    private static uint lastLeve;
    private static int repeats;
    private static string? pendingLog;
    private static string? pendingChat;

    internal static void OnTimeout(TaskManagerTask task, ref long remainingTimeMS)
    {
        if (task.Configuration != null)
            return;

        var leve = SchedulerMain.CurrentLeve;
        if (task.Name == lastStep && leve == lastLeve)
            repeats++;
        else
        {
            lastStep = task.Name;
            lastLeve = leve;
            repeats = 1;
        }

        Svc.Log.Information($"[ChilledLeves] 步驟「{task.Name}」逾時（理符 {leve}，連續第 {repeats} 次；{RepeatLimit} 次就停止）。");
        if (repeats >= RepeatLimit)
        {
            var leveName = LeveDictionary.TryGetValue(leve, out var d) ? d.LeveName : leve.ToString();
            Request($"[ChilledLeves] 步驟「{task.Name}」在理符「{leveName}」（{leve}）連續逾時 {repeats} 次，停止理符自動化。",
                "[Chilled Leves] The step \"??\" timed out on leve \"??\" ?? times in a row, so the leve run was stopped.".Loc(StepLabel(task.Name), leveName, repeats));
        }
    }

    /// <summary>被計數的那一步只要完成一次就不算「連續」。</summary>
    internal static void OnCompletion(TaskManagerTask task, ref bool? isCompleted)
    {
        if (lastStep != null && task.Name == lastStep)
            ResetCount();
    }

    /// <summary>要求下一次 <see cref="ProcessPending"/> 自停；同一輪只留第一個原因。</summary>
    internal static void Request(string logLine, string chatLine)
    {
        if (pendingLog != null)
            return;
        pendingLog = logLine;
        pendingChat = chatLine;
    }

    internal static void ProcessPending()
    {
        var log = pendingLog;
        var chat = pendingChat;
        if (log == null)
            return;
        pendingLog = null;
        pendingChat = null;

        if (!SchedulerMain.AreWeTicking)
        {
            Svc.Log.Information($"{log}（理符自動化已經停止，未動作）");
            return;
        }

        SchedulerMain.StopBySelf();
        Svc.Log.Information(log);
        if (chat != null)
            Svc.Chat.Print(chat);
    }

    /// <summary>停止時呼叫：下一輪重新計數，殘留的要求作廢。</summary>
    internal static void Reset()
    {
        ResetCount();
        pendingLog = null;
        pendingChat = null;
    }

    private static void ResetCount()
    {
        lastStep = null;
        lastLeve = 0;
        repeats = 0;
    }

    private static string StepLabel(string name) => name switch
    {
        "Changing Class" => "Changing class".Loc(),
        "Teleporting to Aetheryte" or "Teleporting to Limsa Lower" => "Teleport".Loc(),
        "Teleporting Via Other Aethernet" => "Aethernet".Loc(),
        _ when name.StartsWith("Heading to: ", StringComparison.Ordinal) => "Aethernet".Loc(),
        _ => name,
    };
}

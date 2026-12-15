using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ChilledLeves.Scheduler.Handlers;

internal static unsafe class PlayerHandlers
{
    public static float Distance(this Vector3 v, Vector3 v2)
    {
        return new Vector2(v.X - v2.X, v.Z - v2.Z).Length();
    }
    /// <summary>
    /// 本函式跑在排程 tick(高頻),因此不寫 log;取不到 agent 時回 <c>true</c>
    /// (fail-closed:唯一的呼叫端 TaskNavMoveTo 看到「還在移動」會回 false 繼續等,
    /// 而不是誤判成「已停下」往下推進)。
    /// </summary>
    public static unsafe bool IsMoving()
    {
        var agent = AgentMapOrNull();
        return agent == null || agent->IsPlayerMoving;
    }
}

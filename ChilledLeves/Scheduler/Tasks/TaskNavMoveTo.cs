using ChilledLeves.Scheduler.Handlers;
using ECommons.Automation.NeoTaskManager;
using ECommons.GameHelpers;

namespace ChilledLeves.Scheduler.Tasks
{
    internal static class TaskMoveTo
    {
        /// <summary>ChilledLeves 自己送的尋路可能還在算（送出後還沒看到它算完）。只在框架執行緒讀寫。</summary>
        internal static bool IssuedPathfind;

        internal unsafe static void Enqueue(Vector3 targetPosition, string destination, bool fly, float toleranceDistance = 3f)
        {
            var stall = new NoProgressGate(NoProgressMs, NoProgressRestarts);
            P.taskManager.Enqueue(() => MoveTo(targetPosition, fly, toleranceDistance, stall, destination), destination, configuration: DConfig);
        }

        internal const int NoProgressMs = 15_000;
        internal const int NoProgressRestarts = 2;

        internal unsafe static bool? MoveTo(Vector3 targetPosition, bool fly, float toleranceDistance = 3f, NoProgressGate? stall = null, string destination = "")
        {
            // 算完就不再是「自己的尋路」：之後的進行中可能是別的插件送的，停止時不能拿它當理由全域取消。
            if (IssuedPathfind && !P.navmesh.PathfindInProgress()) IssuedPathfind = false;
            var playerPos = Player.GameObject->Position;
            if (targetPosition.Distance(playerPos) <= toleranceDistance)
            {
                NoteVerticalGap(targetPosition, playerPos);
                // 只停自己送的路線（vnavmesh 認擁有者）；等別人的路線時被帶到這裡不停。
                P.navmesh.StopOwn();
                return true;
            }
            if (P.navmesh.PathfindInProgress() || P.navmesh.IsRunning() || PlayerHandlers.IsMoving())
                return stall == null ? false : CheckStall(stall, destination);

            IssuedPathfind = true;
            P.navmesh.PathfindAndMoveToOwn(targetPosition, fly);
            // 🔴 不要直接寫 vnavmesh 的全域開關:那是無主的,寫下去沒有人負責還。
            //    走 AlignCameraManager 才會在排程停止/外掛卸載時還原成使用者原本的設定。
            AlignCameraManager.SuppressNow();
            return false;
        }
        // 回 false＝繼續等（含已停掉、下一幀重送）；回 null＝放棄：中止佇列並自停，不當成已到。讀不到（舊版 vnav）＝0＝照舊等。
        private static bool? CheckStall(NoProgressGate stall, string destination)
        {
            var noProgressMs = P.navmesh.NoProgressMsOwn();
            var verdict = stall.Observe(noProgressMs);
            if (verdict == NoProgressGate.Verdict.Wait)
                return false;

            Svc.Log.Information($"[ChilledLeves] 前往「{destination}」的路徑已 {noProgressMs / 1000} 秒沒有進展（門檻 {stall.ThresholdMs / 1000} 秒）。");
            P.navmesh.StopOwn();
            IssuedPathfind = false;
            if (verdict == NoProgressGate.Verdict.Restart)
            {
                Svc.Log.Information($"[ChilledLeves] 停掉自己的路徑、下一幀從目前位置重新尋路（第 {stall.Restarts}/{stall.MaxRestarts} 次）。");
                return false;
            }
            StuckStop.Request($"[ChilledLeves] 前往「{destination}」重新尋路 {stall.MaxRestarts} 次後仍沒有進展，放棄移動並停止理符自動化。",
                "[Chilled Leves] Movement got stuck and recalculating the route ?? times did not help, so the leve run was stopped. Move away from where you are stuck, then press Start again.".Loc(stall.MaxRestarts));
            return null;
        }

        // 到達判定只看水平距離（PlayerHandlers.Distance），排程決策用立體距離：先記證據，不改判定。
        // 高度差超過 3 米就記一行 Information，同一個目標點只記一次（最多 32 個）。
        private static readonly System.Collections.Generic.HashSet<Vector3> loggedVerticalGap = [];

        private static void NoteVerticalGap(Vector3 target, Vector3 player)
        {
            var dy = player.Y - target.Y;
            if (MathF.Abs(dy) > 3f && loggedVerticalGap.Count < 32 && loggedVerticalGap.Add(target))
                Svc.Log.Information($"[ChilledLeves] 移動到達（水平距離已到）但高度差 {dy:F1} 米：目標 ({target.X:F1}, {target.Y:F1}, {target.Z:F1})、角色 Y {player.Y:F1}、區域 {Svc.ClientState.TerritoryType}");
        }

        private static TaskManagerConfiguration DConfig => new(timeLimitMS: 10 * 60 * 1000, abortOnTimeout: false);
    }
}

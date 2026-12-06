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
            P.taskManager.Enqueue(() => MoveTo(targetPosition, fly, toleranceDistance), destination, configuration: DConfig);
        }
        internal unsafe static bool? MoveTo(Vector3 targetPosition, bool fly, float toleranceDistance = 3f)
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
            if (P.navmesh.PathfindInProgress() || P.navmesh.IsRunning() || PlayerHandlers.IsMoving()) return false;

            IssuedPathfind = true;
            P.navmesh.PathfindAndMoveToOwn(targetPosition, fly);
            // 🔴 不要直接寫 vnavmesh 的全域開關:那是無主的,寫下去沒有人負責還。
            //    走 AlignCameraManager 才會在排程停止/外掛卸載時還原成使用者原本的設定。
            AlignCameraManager.SuppressNow();
            return false;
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

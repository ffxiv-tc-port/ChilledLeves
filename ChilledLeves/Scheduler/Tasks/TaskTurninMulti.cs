using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ChilledLeves.Scheduler.Tasks
{
    internal static class TaskTurninMulti
    {
        internal static unsafe void Enqueue(uint zoneId)
        {
            foreach (var leve in C.workList)
            {
                var leveId = leve.LeveID;
                var turninNPC = CraftDictionary[leveId].LeveTurninVendorID;
                var leveName = LeveDictionary[leveId].LeveName;
                var npcZone = LeveNPCDict[turninNPC].ZoneID;

                // 已接但材料不夠的不排：排了只會卡在交納視窗，等 2 分鐘逾時停機。
                if (npcZone == zoneId && IsAccepted(leveId)
                    && GetItemCount((int)CraftDictionary[leveId].ItemID) >= CraftDictionary[leveId].TurninAmount)
                {
                    P.taskManager.Enqueue(() => PluginInfo($"Starting the turnin process for LeveID: {leveId} | Levename: {leveName}"), "Log Message");
                    TaskTarget.Enqueue(turninNPC);
                    TaskInteract.Enqueue(turninNPC);
                    TaskTurnin.Enqueue(leveName, leveId);
                    TaskUpdateWorkList.Enqueue(leveId);
                    if (C.IncreaseDelay)
                        P.taskManager.EnqueueDelay(1000);
                }
            }
        }
    }
}

using ChilledLeves.Scheduler.Handlers;
using ECommons.ExcelServices;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace ChilledLeves.Scheduler.Tasks
{
    internal static class TaskClassChange
    {
        /// <summary>連續幾次節流檢查（每次 500 毫秒，約 3 秒）都找不到該職業的套裝才停，避開套裝資料還沒讀齊的瞬間。</summary>
        private const int MissingGearsetLimit = 6;
        private static int missingGearsetChecks;

        public static void Enqueue(Job jobID)
        {
            P.taskManager.Enqueue(() => { missingGearsetChecks = 0; }, "Reset gearset check");
            P.taskManager.Enqueue(() => ChangeClass(jobID), "Changing Class");
        }

        internal unsafe static bool? ChangeClass(Job jobID)
        {
            if (GetClassJobId() == (uint)jobID)
                return true;

            if (EzThrottler.Throttle("Equipping class"))
            {
                var gearsets = RaptureGearsetModule.Instance();
                // RaptureGearsetModule.Instance() 走 UIModule，未登入／UI 尚未建立時回 null。
                // 取不到就回 false ＝ 與本方法尾端相同的「這次沒換成，下個 tick 再試」。
                if (gearsets == null)
                    return false;

                var found = false;
                foreach (ref var gs in gearsets->Entries)
                {
                    if (!gearsets->IsValidGearset(gs.Id)) continue;
                    if ((Job)gs.ClassJob == jobID)
                    {
                        found = true;
                        if (gs.Flags.HasFlag(RaptureGearsetModule.GearsetFlag.MainHandMissing))
                        {
                            if (TryGetAddonByName<AtkUnitBase>("SelectYesno", out var selectYesno) && IsAddonActive("SelectYesno"))
                            {
                                GenericHandlers.FireCallback("SelectYesno", true, 0);
                            }
                            else
                            {
                                gearsets->EquipGearset(gs.Id);
                            }
                        }
                        else
                        {
                            gearsets->EquipGearset(gs.Id);
                        }
                    }
                }

                if (found)
                    missingGearsetChecks = 0;
                else if (++missingGearsetChecks >= MissingGearsetLimit)
                {
                    // 回 null 清佇列；真正的停止與提示由 StuckStop 在同一幀稍後做，免得排程每 20 秒重排換職業。
                    missingGearsetChecks = 0;
                    var jobName = Svc.Data.GetExcelSheet<ClassJob>().GetRowOrDefault((uint)jobID)?.Name.ToString() ?? jobID.ToString();
                    StuckStop.Request($"[ChilledLeves] 找不到 {jobName}（{jobID}）的套裝，停止理符自動化。",
                        "[Chilled Leves] No gearset for ?? was found, so the leve run was stopped. Save a gearset for that class, then press Start again.".Loc(jobName));
                    return null;
                }
            }

            return false;
        }
    }
}

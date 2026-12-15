using ChilledLeves.Scheduler.Tasks;
using Dalamud.Game.ClientState.Objects.SubKinds;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using ECommons.Logging;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using System.Collections.Generic;

#nullable disable
namespace ChilledLeves.Scheduler
{
    internal static unsafe class SchedulerMain
    {
        internal static bool AreWeTicking;
        internal static bool EnableTicking
        {
            get => AreWeTicking;
            private set => AreWeTicking = value;
        }
        internal static bool EnablePlugin()
        {
            EnableTicking = true;
            return true;
        }
        /// <summary>使用者按下的停止（停止鈕、<c>/chilledleves stop</c>、<c>ChilledLeves.StopAll</c> 急停）：照舊全域停 vnavmesh 路徑。</summary>
        internal static bool StopByUser()
        {
            EndRunFlags();
            // 先撤掉自己（帶擁有者）的請求：vnavmesh 卡住重試時用原擁有者重送的算路，下面的全域判斷看不到。
            P.navmesh.StopOwn();
            // 先取消自己送出、還在算的尋路，再停路徑；全域取消會連別的插件的尋路一起取消，所以只在這時才呼叫。
            if (TaskMoveTo.IssuedPathfind && P.navmesh.PathfindInProgress())
                P.navmesh.PathfindCancelAll();
            TaskMoveTo.IssuedPathfind = false;
            P.navmesh.Stop();
            EndRunQueues();
            return true;
        }

        /// <summary>流程自己停手（清單做完、沒額度、等級到、步驟逾時、交納清單對不上）：只停 ChilledLeves 自己送的移動。</summary>
        internal static bool StopBySelf()
        {
            EndRunFlags();
            TaskMoveTo.IssuedPathfind = false;
            var r = P.navmesh.StopOwn();
            if (r.HadIssued)
                Svc.Log.Information($"[ChilledLeves] 理符自動化自己停止，只停自己的移動：{r.Why}（{r.Kind}）");
            EndRunQueues();
            return true;
        }

        /// <summary>排程自己判定該停（清單做完、沒額度、沒有可做的理符）：照 <see cref="StopBySelf"/> 停，log 與聊天欄各一行。</summary>
        private static void StopBySelfWithNotice(string logLine, string chatLine)
        {
            StopBySelf();
            Svc.Log.Information(logLine);
            Svc.Chat.Print(chatLine);
        }

        private static void EndRunFlags()
        {
            EnableTicking = false;
            GatheringMode = false;
            WorkListMode = false;
        }

        private static void EndRunQueues()
        {
            P.taskManager.Abort();
            // 交納視窗逐格點選是另一個自己跑的佇列，不清的話停止後仍會繼續點。
            Handlers.GenericManager.Reset();
            Handlers.StuckStop.Reset();
            CurrentLeve = 0;
            ReturnCycledToWorkList();
        }

        /// <summary>把這一輪移出工作清單的項目併回（跳過的照原次數放回；做完的依 <see cref="KeepLeves"/>）。</summary>
        internal static void ReturnCycledToWorkList()
        {
            foreach (var kpd in ListCycled)
            {
                if (!C.workList.Any(e => e.LeveID == kpd.LeveID))
                {
                    if (KeepLeves)
                    {
                        if (kpd.InputValue == 0)
                            kpd.InputValue = 1;
                        C.workList.Add(new LeveEntry { LeveID = kpd.LeveID, InputValue = kpd.InputValue});
                    }
                    else if (kpd.InputValue != 0)
                        C.workList.Add(new LeveEntry { LeveID = kpd.LeveID, InputValue = kpd.InputValue});
                }
            }

            ListCycled.Clear();
        }

        /// <summary>最近一次排程決策的理符（給 <see cref="Handlers.StuckStop"/> 判「同一張連續逾時」）；停止時歸零。</summary>
        internal static uint CurrentLeve;
        internal static string CurrentProcess = "";
        internal static bool KeepLeves = false;
        internal static bool GatheringMode = false;
        internal static bool WorkListMode = false;
        private static int MinMountDistance = 25;
        private static float InteractDistance = 6.8f;

        internal static void HandleMountAndMove(Vector3 NpcLocation, uint npcId)
        {
            bool fly = false;
            bool mount = LeveNPCDict[npcId].Mount;
            Vector3 NpcInteractZone = LeveNPCDict[npcId].NPCInteractZone;

            // if mounting is required/is an option
            if (mount && Player.DistanceTo(NpcLocation) > 25)
            {
                TaskMountUp.Enqueue();
                if (LeveNPCDict[npcId].Fly.HasValue && Player.DistanceTo(NpcLocation) > 50)
                {
                    fly = true;
                }
            }

            // if the player is too far away from the NPC
            if (Player.DistanceTo(NpcLocation) >= InteractDistance)
            {
                TaskMoveTo.Enqueue(NpcInteractZone, "LeveNPC", fly, 0.5f);
            }
        }

        internal static void Tick()
        {
            if (AreWeTicking)
            {
                if (GenericThrottle)
                {
                    if (LogGate.VerboseEnabled)
                        PluginLog.Verbose("We are currently running");
                    if (!P.taskManager.IsBusy)
                    {
                        if (WorkListMode)
                        {
                            if (LogGate.VerboseEnabled)
                                PluginLog.Verbose("Plugin is running in worklist mode");

                            uint leve = 0;
                            bool readyForTurnin = false;
                            bool hasLeves = false;
                            if (C.workList.Count > 0)
                            {
                                if (LogGate.VerboseEnabled)
                                    PluginLog.Verbose("Current Worklist Count is more than 0, seeing if we have any valid entries");
                                // Checking initially to see if any leves can be turned in
                                // 迴圈中途會移除項目後繼續看下一筆：用索引走（List 的 foreach 移除後下一次 MoveNext 必擲例外）。
                                var workList = C.workList;
                                for (var i = 0; i < workList.Count; i++)
                                {
                                    var entry = workList[i];
                                    if (entry.InputValue == 0)
                                    {
                                        PluginDebug($"LeveID: {entry.LeveID} is 0, adding to Leve Entry");
                                        if (!ListCycled.Any(e => e.LeveID == entry.LeveID))
                                        {
                                            if (entry.InputValue == 0)
                                                entry.InputValue = 1;
                                            ListCycled.Add(new LeveEntry { LeveID = entry.LeveID, InputValue = 0 });
                                            PluginDebug($"List Cycled entry added {entry.LeveID}");
                                        }
                                        workList.RemoveAt(i--);
                                    }
                                    else if (entry.InputValue != 0)
                                    {
                                        if (!readyForTurnin)
                                        {
                                            if (LogGate.VerboseEnabled)
                                                PluginVerbos($"Checking to see if the leve can be grabbed/turned in. LeveID: {entry.LeveID}");
                                            var currentAmount = GetItemCount((int)CraftDictionary[entry.LeveID].ItemID);
                                            var necessaryAmount = CraftDictionary[entry.LeveID].TurninAmount;

                                            if (IsAccepted(entry.LeveID) && currentAmount >= necessaryAmount)
                                            {
                                                if (LogGate.VerboseEnabled)
                                                    PluginVerbos($"LeveID: {entry.LeveID} has been accepted. Checking to see if it can be turned in");
                                                leve = entry.LeveID;
                                                readyForTurnin = true;
                                                break;
                                            }
                                        }
                                    }
                                }
                                if (!readyForTurnin)
                                {
                                    if (LogGate.VerboseEnabled)
                                        PluginLog.Verbose("No items are ready for turnin/");
                                    for (var i = 0; i < workList.Count; i++)
                                    {
                                        var entry = workList[i];
                                        if (entry.InputValue == 0)
                                        {
                                            PluginDebug($"LeveID: {entry.LeveID} is 0, adding to Leve Entry");
                                            if (!ListCycled.Any(e => e.LeveID == entry.LeveID))
                                            {
                                                if (entry.InputValue == 0)
                                                    entry.InputValue = 1;
                                                ListCycled.Add(new LeveEntry { LeveID = entry.LeveID, InputValue = 0 });
                                                PluginDebug($"List Cycled entry added {entry.LeveID}");
                                            }
                                            workList.RemoveAt(i--);
                                        }
                                        else if (entry.InputValue != 0)
                                        {
                                            if (LogGate.VerboseEnabled)
                                                PluginVerbos($"Worklist has found that: {entry.LeveID} has an amount that isn't set to 0. Starting to work on this turnin process");
                                            var templeve = entry.LeveID;
                                            var currentAmount = GetItemCount((int)CraftDictionary[templeve].ItemID);
                                            var necessaryAmount = CraftDictionary[templeve].TurninAmount;
                                            bool isLevel = LeveDictionary[templeve].Level <= Player.GetUnsyncedLevel((Job)LeveDictionary[templeve].EcomJob);
                                            bool canTurnin = currentAmount >= necessaryAmount;

                                            // 還沒接、花費大於剩餘額度（大規模理符要 10 點）：比照材料不夠移出、改試下一張，停止時放回。
                                            if (canTurnin && isLevel && !IsAccepted(templeve) && LeveDictionary[templeve].AllowanceCost > Allowances)
                                            {
                                                PluginInfo($"[ChilledLeves] 理符「{LeveDictionary[templeve].LeveName}」（{templeve}）要 {LeveDictionary[templeve].AllowanceCost} 點額度，目前只剩 {Allowances}，先移出工作清單，停止時會放回。");
                                                if (!ListCycled.Any(e => e.LeveID == entry.LeveID))
                                                    ListCycled.Add(new LeveEntry { LeveID = entry.LeveID, InputValue = entry.InputValue });
                                                workList.RemoveAt(i--);
                                            }
                                            else if (canTurnin && isLevel)
                                            {
                                                if (LogGate.VerboseEnabled)
                                                    PluginVerbos("You have the necessary amount/is the proper level to run this leve. Grabbing/Turning In");
                                                hasLeves = true;
                                                leve = templeve;
                                                break;
                                            }
                                            else if (!canTurnin || !isLevel)
                                            {
                                                PluginVerbos("You do not have the amount to complete this turnin, skipping leve");
                                                if (!ListCycled.Any(e => e.LeveID == entry.LeveID))
                                                {
                                                    ListCycled.Add(new LeveEntry { LeveID = entry.LeveID, InputValue = entry.InputValue });
                                                    PluginDebug($"List Cycled entry added {entry.LeveID}");
                                                }
                                                workList.RemoveAt(i--);
                                            }
                                        }
                                    }
                                }
                                if (hasLeves || readyForTurnin)
                                {
                                    PluginLog.Information($"Cost: {LeveDictionary[leve].AllowanceCost} | Current Amount: {Allowances}");
                                    CurrentLeve = leve;

                                    if (IsAccepted(leve))
                                    {
                                        var npc = CraftDictionary[leve].LeveTurninVendorID;
                                        var zoneID = LeveNPCDict[npc].ZoneID;
                                        var aetheryte = LeveNPCDict[npc].Aetheryte;
                                        var NPCLocation = LeveNPCDict[npc].NPCLocation;

                                        if (IsInZone(zoneID))
                                        {
                                            P.taskManager.Enqueue(() => PluginInfo("Player is the correct zone, checking to see if they're in the right distance"), "Log Message");
                                            P.taskManager.Enqueue(() => PluginInfo($"Distance to NPC: {Player.DistanceTo(NPCLocation)} Interact Distance: {InteractDistance}"), "Log Message");
                                            if (Player.DistanceTo(NPCLocation) <= InteractDistance)
                                            {
                                                P.taskManager.Enqueue(() => PluginInfo("Close to the NPC, Starting Turnin Process"), "Log Message");
                                                TaskTurninMulti.Enqueue(zoneID);
                                            }
                                            else 
                                            {
                                                HandleMountAndMove(NPCLocation, npc);
                                            }
                                        }
                                        else if (!IsInZone(zoneID))
                                        {
                                            TaskTeleport.Enqueue(aetheryte, zoneID);
                                        }
                                    }
                                    else if (!IsAccepted(leve) && (LeveDictionary[leve].AllowanceCost <= Allowances))
                                    {
                                        PluginLog.Information($"Leve Allowance is {Allowances}, Cost of the leve is: {LeveDictionary[leve].AllowanceCost}");

                                        var npc = LeveDictionary[leve].LeveVendorID;
                                        var zoneID = LeveNPCDict[npc].ZoneID;
                                        var aetheryte = LeveNPCDict[npc].Aetheryte;
                                        var NPCLocation = LeveNPCDict[npc].NPCLocation;
                                        var requiredLevel = LeveDictionary[leve].Level;
                                        var jobID = LeveDictionary[leve].EcomJob;
                                        var buttonSelected = 0;
                                        if (LeveDictionary[leve].AllowanceCost == 10)
                                        {
                                            if (CrafterJobList.Contains((int)jobID))
                                            {
                                                buttonSelected = LeveNPCDict[npc].LSCrafterButton;
                                            }
                                            else if (GatheringJobList.Contains((int)jobID))
                                            {
                                                buttonSelected = LeveNPCDict[npc].LSGatherButton;
                                            }
                                        }
                                        else if (GatheringJobList.Contains((int)jobID))
                                        {
                                            buttonSelected = LeveNPCDict[npc].GatheringButton;
                                        }
                                        else if (CrafterJobList.Contains((int)jobID))
                                        {
                                            buttonSelected = LeveNPCDict[npc].CrafterButton;
                                        }
                                        TaskClassChange.Enqueue(jobID);

                                        if (IsInZone(zoneID))
                                        {
                                            if (Player.DistanceTo(NPCLocation) < InteractDistance)
                                            {
                                                TaskTarget.Enqueue(npc);
                                                if (!C.GrabMulti)
                                                {
                                                    TaskGrabLeve.Enqueue(leve, npc, buttonSelected);
                                                }
                                                else if (C.GrabMulti)
                                                {
                                                    TaskGrabMultiLeves.Enqueue(npc, buttonSelected);
                                                }
                                                if (C.IncreaseDelay)
                                                    P.taskManager.EnqueueDelay(1000);
                                            }
                                            else 
                                            {
                                                HandleMountAndMove(NPCLocation, npc);
                                            }
                                        }
                                        else if (!IsInZone(zoneID))
                                        {
                                            P.taskManager.EnqueueDelay(500);
                                            TaskLevelChecker.Enqueue(requiredLevel);
                                            TaskTeleport.Enqueue(aetheryte, zoneID);
                                        }
                                    }
                                    else
                                    {
                                        // 上面的移出已排除「未接且額度不夠」；走到這裡＝判斷有漏，停下來說清楚，不要空轉。
                                        StopBySelfWithNotice(
                                            $"[ChilledLeves] 理符 {leve} 既不能交也不能接（花費 {LeveDictionary[leve].AllowanceCost}、額度 {Allowances}），停止理符自動化。",
                                            "[Chilled Leves] The leve run was stopped because the next leve could neither be turned in nor accepted. Leve allowances left: ??.".Loc(Allowances));
                                    }
                                }
                            }
                            else
                            {
                                var skipped = ListCycled.Any(e => e.InputValue != 0);
                                if (skipped && Allowances == 0)
                                {
                                    StopBySelfWithNotice("[ChilledLeves] 理符額度用完，停止理符自動化並把沒做的放回清單。",
                                        "[Chilled Leves] You have no leve allowances left, so the leve run was stopped and the remaining leves were put back on the worklist.".Loc());
                                }
                                else if (skipped)
                                {
                                    StopBySelfWithNotice($"[ChilledLeves] 工作清單剩下的理符這次都做不了（跳過 {ListCycled.Count(e => e.InputValue != 0)} 張），停止理符自動化並放回清單。",
                                        "[Chilled Leves] None of the remaining leves on the worklist can be done right now (not enough items, level too low, not enough allowances, or not offered by the NPC), so the leve run was stopped and they were put back on the worklist. Leve allowances left: ??.".Loc(Allowances));
                                }
                                else if (ListCycled.Count == 0)
                                {
                                    StopBySelfWithNotice("[ChilledLeves] 工作清單是空的，停止理符自動化。",
                                        "[Chilled Leves] The worklist is empty, so the leve run was stopped.".Loc());
                                }
                                else
                                {
                                    StopBySelfWithNotice("[ChilledLeves] 工作清單做完了，停止理符自動化。",
                                        "[Chilled Leves] The worklist is finished, so the leve run was stopped.".Loc());
                                }
                            }
                        }
                        else if (GatheringMode)
                        {
                            RefreshSelectedLeves();
                            Job ecomJob = EcomJobFinder(C.ClassJobType);
                            TaskClassChange.Enqueue(ecomJob);

                            uint leveId = 0;
                            bool isHighEnough = false;
                            bool isReadyforTurnin = false;
                            bool canGrab = false;
                            var classLevel = UIState.Instance()->PlayerState.ClassJobLevels;

                            if (C.RunUntilSelected == "Lv." && Player.GetUnsyncedLevel(ecomJob) >= C.LevelSliderInput)
                            {
                                string ChatText = "You have hit the level set, stopping the farming process";
                                PluginVerbos(ChatText);
                                Svc.Chat.Print(ChatText.Loc());
                                StopBySelf();
                            }
                            else if (C.RunUntilSelected == "All Leves Complete" && AllCompleted())
                            {
                                string ChatText = "All leves have been completed on for this class, topping the process";
                                PluginVerbos(ChatText);
                                Svc.Chat.Print(ChatText.Loc());
                                StopBySelf();
                            }
                            else
                            {
                                foreach (var leve in SelectedLeves)
                                {
                                    leveId = leve;

                                    if (LeveDictionary[leveId].Level <= Player.GetUnsyncedLevel(ecomJob))
                                    {
                                        if (!isHighEnough)
                                            isHighEnough = true;

                                        var itemId = CraftDictionary[leveId].ItemID;
                                        var currentAmount = GetItemCount((int)itemId);
                                        var turninAmount = CraftDictionary[leveId].TurninAmount;
                                        var questCheck = HasAcceptedLeve();
                                        if (questCheck != 0 && IsAccepted(questCheck))
                                        {
                                            if (LogGate.VerboseEnabled)
                                                PluginVerbos($"LeveId: {leveId} has been found and can be turned in. Proceeding onto the turnin process");
                                            leveId = HasAcceptedLeve();
                                            isReadyforTurnin = true;
                                            break;
                                        }
                                        else if (currentAmount >= turninAmount)
                                        {
                                            if (LogGate.VerboseEnabled)
                                                PluginVerbos($"LeveId: {leveId} | leveName: {LeveDictionary[leveId].LeveName} has enough, but hasn't been accepted yet");
                                            canGrab = true;
                                            break;
                                        }
                                    }
                                }

                                if (isReadyforTurnin || canGrab)
                                    CurrentLeve = leveId;

                                if (!isReadyforTurnin && canGrab)
                                {
                                    if (LogGate.VerboseEnabled)
                                        PluginVerbos("No leves are ready for turnin, but you can grab a leve thankfully");
                                }

                                if (isReadyforTurnin)
                                {
                                    var Turninnpc = CraftDictionary[leveId].LeveTurninVendorID;
                                    var LeveName = LeveDictionary[leveId].LeveName;
                                    var zoneID = LeveNPCDict[Turninnpc].ZoneID;
                                    var aetheryte = LeveNPCDict[Turninnpc].Aetheryte;
                                    var NPCLocation = LeveNPCDict[Turninnpc].NPCLocation;

                                    if (IsInZone(zoneID))
                                    {
                                        if (Player.DistanceTo(NPCLocation) < InteractDistance)
                                        {
                                            TaskTarget.Enqueue(Turninnpc);
                                            TaskInteract.Enqueue(Turninnpc);
                                            TaskTurnin.Enqueue(LeveName, leveId);
                                            TaskUpdateWorkList.Enqueue(leveId);
                                        }
                                        else
                                        {
                                            HandleMountAndMove(NPCLocation, Turninnpc);
                                        }
                                    }
                                    else if (!IsInZone(zoneID))
                                    {
                                        TaskTeleport.Enqueue(aetheryte, zoneID);
                                    }
                                }
                                else if (canGrab && LeveDictionary[leveId].AllowanceCost <= Allowances)
                                {
                                    var npc = LeveDictionary[leveId].LeveVendorID;
                                    var zoneID = LeveNPCDict[npc].ZoneID;
                                    var aetheryte = LeveNPCDict[npc].Aetheryte;
                                    var NpcInteractZone = LeveNPCDict[npc].NPCInteractZone;
                                    var NpcLocation = LeveNPCDict[npc].NPCLocation;
                                    var requiredLevel = LeveDictionary[leveId].Level;
                                    var jobID = LeveDictionary[leveId].EcomJob;
                                    var buttonSelected = 0;

                                    if (LeveDictionary[leveId].AllowanceCost == 10)
                                    {
                                        if (CrafterJobList.Contains((int)jobID))
                                        {
                                            buttonSelected = LeveNPCDict[npc].LSCrafterButton;
                                        }
                                        else if (GatheringJobList.Contains((int)jobID))
                                        {
                                            buttonSelected = LeveNPCDict[npc].LSGatherButton;
                                        }
                                    }
                                    else
                                    {
                                        buttonSelected = LeveNPCDict[npc].GatheringButton;
                                    }

                                    if (IsInZone(zoneID))
                                    {
                                        if (Player.DistanceTo(NpcLocation) <= 6.8f)
                                        {
                                            TaskTarget.Enqueue(npc);
                                            TaskGrabPrioLeve.Enqueue(npc, buttonSelected);
                                        }
                                        else
                                        {
                                            HandleMountAndMove(NpcLocation, npc);
                                        }
                                    }
                                    else if (!IsInZone(zoneID))
                                    {
                                        PluginVerbos("Not in the correct zone, heading to the proper one.");
                                        PluginVerbos($"NPC Id = {npc}");
                                        PluginVerbos($"NPC Name: {LeveNPCDict[npc].Name}");
                                        PluginVerbos($"Zone: {ZoneName(LeveNPCDict[npc].ZoneID)}");
                                        TaskClassChange.Enqueue(jobID);
                                        P.taskManager.EnqueueDelay(500);
                                        TaskLevelChecker.Enqueue(requiredLevel);
                                        TaskTeleport.Enqueue(aetheryte, zoneID);
                                    }
                                }
                                else if (SelectedLeves.Count == 0)
                                {
                                    StopBySelfWithNotice($"[ChilledLeves] 採集模式：所選委託人（{C.SelectedNpcId}）與職業類型（{C.ClassJobType}）沒有支援的理符，停止理符自動化。",
                                        "[Chilled Leves] The selected NPC and class have no supported leves, so the leve run was stopped.".Loc());
                                }
                                else
                                {
                                    StopBySelfWithNotice($"[ChilledLeves] 採集模式：{SelectedLeves.Count} 張候選理符目前都不能接或交（額度 {Allowances}），停止理符自動化。",
                                        "[Chilled Leves] None of the leves for the selected NPC can be accepted or turned in right now (not enough items, level too low, or not enough allowances), so the leve run was stopped. Leve allowances left: ??.".Loc(Allowances));
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

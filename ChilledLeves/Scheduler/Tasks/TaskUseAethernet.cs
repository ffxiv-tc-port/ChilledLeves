using ChilledLeves.Scheduler.Handlers;
using ECommons.Throttlers;
using ECommons.UIHelpers;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Collections.Generic;

namespace ChilledLeves.Scheduler.Tasks
{
    internal static class TaskUseAethernet
    {
        public static void Enqueue(uint ZoneID)
        {
            P.taskManager.Enqueue(() => PlayerNotBusy(), "Waiting for player to not be busy");
            if (ZoneID == 129 || ZoneID == 128)
            {
                TaskMoveTo.Enqueue(AethernetDict[ZoneID].CrystalLoc, "Aetheryte in the City", false, 5);
                TaskTarget.Enqueue(AethernetDict[ZoneID].AetheryteID);
                TaskInteract.Enqueue(AethernetDict[ZoneID].AetheryteID);
                P.taskManager.Enqueue(() => LimsaAethernet(ZoneID), $"Heading to: {ZoneID} in Limsa");
            }
            else if (ZoneID == 130 || ZoneID == 819)
            {
                Vector3 MainCityAether = AethernetDict[ZoneID].CrystalLoc;
                uint aetheryte = AethernetDict[ZoneID].AetheryteID;

                TaskMoveTo.Enqueue(MainCityAether, "Main Cities Aetheryte", false, 5);
                TaskTarget.Enqueue(aetheryte);
                TaskInteract.Enqueue(aetheryte);
                P.taskManager.Enqueue(() => OtherAethernet(ZoneID), "Teleporting Via Other Aethernet");
            }
        }

        internal static unsafe bool? LimsaAethernet(uint ZoneID)
        {
            var goalZone = AethernetDict[ZoneID].TeleportZone;
            var aethernetSelect = (int)AethernetDict[ZoneID].Aethernet;

            if (TryGetAddonByName<AtkUnitBase>("SelectString", out var SelectString) && IsAddonReady(SelectString))
            {
                if (EzThrottler.Throttle("Opening Aethernet", 500))
                {
                    NoteSelectString(ZoneID, SelectString);
                    GenericHandlers.FireCallback("SelectString", true, 0);
                }
            }
            else if (TryGetAddonByName<AtkUnitBase>("TelepotTown", out var TelepotTown) && IsAddonReady(TelepotTown))
            {
                if (EzThrottler.Throttle("Going to Aethernet Spot", 100))
                {
                    NoteTelepotTown(ZoneID, aethernetSelect, TelepotTown);
                    GenericHandlers.FireCallback("TelepotTown", true, 11, aethernetSelect);
                }
            }
            else if (IsInZone(goalZone) && IsScreenReady())
            {
                PluginVerbos($"Is in zone: {goalZone}");
                return true;
            }

            return false;
        }

        // 寫死的 SelectString 0 與 TelepotTown 11,<值> 還沒有台服實跑證據：按之前讀當下這一幀的文字，同內容只記一次 Information
        //（最多 32 行），點選照舊。讀取失敗只換成標記文字，不擋點選。
        private static readonly HashSet<string> loggedAethernetMenus = [];

        private static void NoteAethernet(string line)
        {
            if (loggedAethernetMenus.Count < 32 && loggedAethernetMenus.Add(line))
                Svc.Log.Information(line);
        }

        private static unsafe void NoteSelectString(uint zoneId, AtkUnitBase* addon)
        {
            string text;
            try
            {
                var menu = new AddonMaster.SelectString(addon);
                text = menu.EntryCount > 0 ? $"「{menu.Entries[0].Text}」（共 {menu.EntryCount} 項）" : "（沒有選項）";
            }
            catch (Exception e)
            {
                text = $"（讀取失敗：{e.GetType().Name}）";
            }
            NoteAethernet($"[ChilledLeves] 都市傳送網（目標區 {zoneId}）：主水晶選單按索引 0＝{text}");
        }

        private static unsafe void NoteTelepotTown(uint zoneId, int sent, AtkUnitBase* addon)
        {
            string text;
            try
            {
                var reader = new TelepotTownReader(addon);
                var names = reader.Names;
                var data = reader.Entries;
                var byCallback = "（清單裡沒有這個值）";
                for (var i = 0; i < data.Count && i < names.Count; i++)
                {
                    if (data[i].CallbackData == sent)
                    {
                        byCallback = $"「{names[i].Name}」（第 {i} 項）";
                        break;
                    }
                }
                var byIndex = sent >= 0 && sent < names.Count ? $"「{names[sent].Name}」" : "（超出清單）";
                text = $"callback 值 {sent} 對到 {byCallback}；清單第 {sent} 項是 {byIndex}（共 {reader.NumEntries} 項）";
            }
            catch (Exception e)
            {
                text = $"讀取失敗：{e.GetType().Name}";
            }
            NoteAethernet($"[ChilledLeves] 都市傳送網（目標區 {zoneId}）：TelepotTown 送 11,{sent}；{text}");
        }

        /// <summary>TelepotTown 的 AtkValues 版面（與 Lifestream ReaderTelepotTown 相同）：0＝筆數、6 起每 4 格一筆資料、262 起名稱。</summary>
        private sealed unsafe class TelepotTownReader(AtkUnitBase* unitBase, int beginOffset = 0) : AtkReader(unitBase, beginOffset)
        {
            internal uint NumEntries => ReadUInt(0) ?? 0;
            internal List<Entry> Entries => Loop<Entry>(6, 4, 20);
            internal List<NameEntry> Names => Loop<NameEntry>(262, 1, 20);

            internal sealed class NameEntry(nint unitBasePtr, int beginOffset = 0) : AtkReader(unitBasePtr, beginOffset)
            {
                internal string Name => ReadSeString(0)?.GetText() ?? "";
            }

            internal sealed class Entry(nint unitBasePtr, int beginOffset = 0) : AtkReader(unitBasePtr, beginOffset)
            {
                internal uint CallbackData => ReadUInt(3) ?? uint.MaxValue;
            }
        }

        internal static unsafe bool? OtherAethernet(uint ZoneID)
        {
            Vector3 teleportSpot = AethernetDict[ZoneID].TPLocation;
            float teleportRange = AethernetDict[ZoneID].Range;
            int aethernetSelect = (int)AethernetDict[ZoneID].Aethernet;

            if (TryGetAddonByName<AtkUnitBase>("SelectString", out var SelectString) && IsAddonReady(SelectString))
            {
                if (EzThrottler.Throttle("Opening Aethernet", 500))
                {
                    NoteSelectString(ZoneID, SelectString);
                    GenericHandlers.FireCallback("SelectString", true, 0);
                }
            }
            else if (TryGetAddonByName<AtkUnitBase>("TelepotTown", out var TelepotTown) && IsAddonReady(TelepotTown))
            {
                if (EzThrottler.Throttle("Going to Aethernet Spot", 100))
                {
                    NoteTelepotTown(ZoneID, aethernetSelect, TelepotTown);
                    GenericHandlers.FireCallback("TelepotTown", true, 11, aethernetSelect);
                }
            }
            else if (GetDistanceToPlayer(teleportSpot) < teleportRange)
            {
                PluginVerbos($"Is at the distance required for {ZoneID}");
                return true;
            }

            return false;
        }
    }
}

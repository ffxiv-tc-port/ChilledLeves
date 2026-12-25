using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Collections.Generic;
using System.Text;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using CharacterStruct = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using ValueType = FFXIVClientStructs.FFXIV.Component.GUI.ValueType;
using EventHandler = FFXIVClientStructs.FFXIV.Client.Game.Event.EventHandler;

namespace ChilledLeves.Utilities;

/// <summary>
/// 戰鬥理符的唯讀診斷：只讀、不選目標、不送動作、不移動。給「理符怪怎麼辨識」收實機證據用。
/// 契約：只在框架執行緒呼叫；每次重查 QuestManager／content director／物件表，只抄值，原生位址只在同一次掃描內做等值比較。
/// Information 只在值變化時寫（理符欄位、director、附近 NPC 各自比對上一次）；沒有已接的戰鬥理符時只剩每秒一次 16 格掃描。
/// </summary>
public static unsafe class BattleLeveDiag
{
    private const long LeveScanMs = 1000;
    private const long MobScanMs = 5000;
    public const float MobRange = 60f;
    private const int MaxMobLinesPerScan = 20;
    private const int MaxAddonLines = 200;
    private const int MaxAddonTextsPerName = 5;
    private const int MaxAddonLineChars = 800;

    public sealed class LeveSlot
    {
        public int Slot;
        public ushort LeveId;
        public byte Sequence;
        public ushort Flags;
        public ushort Seed;
        public byte ClearClass;
        public bool EverCompleted;
        public string Signature => $"seq={Sequence} flags=0x{Flags:X4} seed={Seed} clearClass={ClearClass} everCompleted={EverCompleted}";
    }

    public sealed class DirectorSnap
    {
        public uint EventId;
        public ushort LeveId;
        public int Rule;
        public byte Variant;
        public byte Sequence;
        public int MaxDifficulty;
        public int ClassJobLevel;
        public uint EventItemId;
        public long StartTs;
        public long EndTs;
        public string ToDoSequence = "";
        public string ObjectiveIds = "";
        public string LeveData = "";
        public string ToDos = "";

        public string Signature => $"eventId=0x{EventId:X8} leve={LeveId} rule={Rule} variant={Variant} seq={Sequence} maxDiff={MaxDifficulty} jobLv={ClassJobLevel} eventItem={EventItemId} todoSeq=[{ToDoSequence}] objectives=[{ObjectiveIds}] leveData=[{LeveData}] todos=[{ToDos}]";
    }

    public sealed class MobSnap
    {
        public uint EntityId;
        public uint BaseId;
        public uint NameId;
        public string Name = "";
        public uint NamePlateIconId;
        public byte DataIcon;
        public ObjectKind Kind;
        public byte SubKind;
        public uint OwnerId;
        public uint EventId;
        public bool HandlerIsDirector;
        public bool InCombat;
        public bool Hostile;
        public byte Battalion;
        public byte TagType;
        public string Tagger = "";
        public string Target = "";
        public bool Targetable;
        public bool Dead;
        public bool NameInLeve;
        public float Distance;
        public uint Hp;
        public uint MaxHp;

        public string Signature => $"base={BaseId} nameId={NameId} 「{Name}」 icon={NamePlateIconId} dataIcon={DataIcon} kind={Kind}/{SubKind} owner=0x{OwnerId:X8} eventId=0x{EventId:X8} handlerIsLeveDirector={HandlerIsDirector} nameInLeve={NameInLeve} combat={InCombat} hostile={Hostile} battalion={Battalion} tag={TagType}:{Tagger} targetable={Targetable} dead={Dead}";
    }

    private static long nextLeveScan;
    private static long nextMobScan;
    private static readonly Dictionary<ushort, LeveSlot> leveState = new();
    private static string directorSig = "";
    private static string contentSig = "";
    private static readonly Dictionary<uint, string> mobSigs = new();
    private static uint mobTerritory;
    private static bool active;
    private static bool mobScanOn;
    private static readonly HashSet<string> addonNamesSeen = new();
    private static readonly Dictionary<string, int> addonTextsPerName = new();
    private static readonly HashSet<string> addonTextsLogged = new();
    private static int addonLines;
    private static bool tickFailureLogged;
    private static bool addonFailureLogged;
    private static IAddonLifecycle.AddonEventDelegate? addonHandler;

    public static void Init()
    {
        addonHandler = OnAddonPostSetup;
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, addonHandler);
    }

    public static void Dispose()
    {
        if (addonHandler != null)
            Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, addonHandler);
        addonHandler = null;
    }

    public static void Tick()
    {
        try
        {
            TickCore();
        }
        catch (Exception e)
        {
            if (!tickFailureLogged)
            {
                tickFailureLogged = true;
                Svc.Log.Information($"[ChilledLeves] 戰鬥理符診斷讀取失敗，本次載入不再記這類錯誤：{e.GetType().Name}: {e.Message}");
            }
        }
    }

    private static void TickCore()
    {
        var now = Environment.TickCount64;
        if (now < nextLeveScan)
            return;
        nextLeveScan = now + LeveScanMs;
        if (Svc.Objects.LocalPlayer == null || Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51])
            return;

        var slots = ReadLeveSlots();
        LogLeveChanges(slots);

        // 沒有已接的戰鬥理符就不會有理符 director：不呼叫原生函式，也不在副本裡寫 content director 的行。
        nint directorAddress = 0;
        var contentInfo = "";
        var director = slots.Count > 0 ? ReadDirector(out directorAddress, out contentInfo) : null;
        if (contentInfo != contentSig)
        {
            if (contentInfo.Length > 0)
                Svc.Log.Information($"[ChilledLeves] 戰鬥理符診斷：{contentInfo}");
            contentSig = contentInfo;
        }
        var sig = director?.Signature ?? "";
        if (sig != directorSig)
        {
            if (director == null)
                Svc.Log.Information("[ChilledLeves] 戰鬥理符診斷：BattleLeveDirector 消失");
            else
                Svc.Log.Information($"[ChilledLeves] 戰鬥理符診斷：BattleLeveDirector {(directorSig.Length == 0 ? "出現" : "變化")}：{sig} start={director.StartTs} end={director.EndTs} 任務欄文字：{ReadToDoListText()}");
            directorSig = sig;
        }

        var wasActive = active;
        active = slots.Count > 0 || director != null;
        if (active != wasActive)
            Svc.Log.Information(active
                ? "[ChilledLeves] 戰鬥理符診斷：開始記錄（有已接的戰鬥理符），開啟的視窗名稱與文字會各記一次"
                : "[ChilledLeves] 戰鬥理符診斷：停止記錄（已接清單沒有戰鬥理符、也沒有 BattleLeveDirector）");

        var territory = Svc.ClientState.TerritoryType;
        var wantMobs = director != null || AnySlotStartsIn(slots, territory);
        if (wantMobs != mobScanOn)
        {
            mobScanOn = wantMobs;
            mobSigs.Clear();
            Svc.Log.Information(wantMobs
                ? $"[ChilledLeves] 戰鬥理符診斷：開始每 {MobScanMs / 1000} 秒記錄 {MobRange:0} 米內的戰鬥 NPC（變化才記）"
                : "[ChilledLeves] 戰鬥理符診斷：停止記錄附近戰鬥 NPC");
        }
        if (territory != mobTerritory)
        {
            mobTerritory = territory;
            mobSigs.Clear();
        }
        if (wantMobs && now >= nextMobScan)
        {
            nextMobScan = now + MobScanMs;
            LogMobChanges(director, directorAddress, slots);
        }
    }

    public static List<LeveSlot> ReadLeveSlots()
    {
        var list = new List<LeveSlot>();
        var qm = QuestManager.Instance();
        if (qm == null)
            return list;
        var quests = qm->LeveQuests;
        for (var i = 0; i < quests.Length; i++)
        {
            ref var w = ref quests[i];
            if (!BattleLeveData.IsBattleLeve(w.LeveId))
                continue;
            list.Add(new LeveSlot
            {
                Slot = i,
                LeveId = w.LeveId,
                Sequence = w.Sequence,
                Flags = w.Flags,
                Seed = w.LeveSeed,
                ClearClass = w.ClearClass,
                EverCompleted = qm->IsLevequestComplete(w.LeveId),
            });
        }
        return list;
    }

    // 從 TickCore 抽出：在那裡用 lambda 捕獲 territory，閉包會在方法入口（節流早退之前）每幀配置。
    private static bool AnySlotStartsIn(List<LeveSlot> slots, ushort territory)
    {
        foreach (var s in slots)
            if (BattleLeveData.ById.TryGetValue(s.LeveId, out var r) && r.StartTerritory == territory)
                return true;
        return false;
    }

    private static void LogLeveChanges(List<LeveSlot> slots)
    {
        foreach (var s in slots)
        {
            var name = BattleLeveData.ById.TryGetValue(s.LeveId, out var row) ? row.Name : "?";
            if (!leveState.TryGetValue(s.LeveId, out var old))
                Svc.Log.Information($"[ChilledLeves] 戰鬥理符診斷：已接 {s.LeveId}「{name}」（格 {s.Slot}）{s.Signature}");
            else if (old.Signature != s.Signature)
                Svc.Log.Information($"[ChilledLeves] 戰鬥理符診斷：{s.LeveId}「{name}」狀態變化 {old.Signature} → {s.Signature}");
            leveState[s.LeveId] = s;
        }
        foreach (var id in leveState.Keys.ToList())
        {
            if (slots.Any(s => s.LeveId == id))
                continue;
            var name = BattleLeveData.ById.TryGetValue(id, out var row) ? row.Name : "?";
            var qm = QuestManager.Instance();
            var everCompleted = qm != null && qm->IsLevequestComplete(id);
            Svc.Log.Information($"[ChilledLeves] 戰鬥理符診斷：{id}「{name}」離開已接清單（交還、放棄或失敗）最後狀態 {leveState[id].Signature}，現在 everCompleted={everCompleted}");
            leveState.Remove(id);
        }
    }

    /// <param name="address">只供同一次掃描內與物件的 EventHandler 做等值比較，不可保存。</param>
    /// <param name="contentInfo">GetContentDirector 的結果描述；不是理符 director 時也是證據。</param>
    /// <remarks>只走 GetContentDirector／GetDirectorTodos（艦隊正式功能用過的路徑），不掃 DirectorModule。</remarks>
    public static DirectorSnap? ReadDirector(out nint address, out string contentInfo)
    {
        address = 0;
        contentInfo = "沒有 content director";
        var ef = EventFramework.Instance();
        if (ef == null)
            return null;
        var content = ef->GetContentDirector();
        if (content == null)
            return null;
        var eid = ((EventHandler*)content)->Info.EventId;
        if (eid.ContentId != EventHandlerContent.BattleLeveDirector)
        {
            contentInfo = $"content director 不是理符 director（EventId=0x{eid.Id:X8}，ContentId=0x{(ushort)eid.ContentId:X4}）";
            return null;
        }
        contentInfo = $"content director 是理符 director（EventId=0x{eid.Id:X8}）";
        var found = (BattleLeveDirector*)content;
        address = (nint)found;

        var dir = (Director*)found;
        var leveDir = (LeveDirector*)found;
        var snap = new DirectorSnap
        {
            EventId = eid.Id,
            LeveId = leveDir->LeveId,
            Rule = found->Rule,
            Variant = found->Variant,
            Sequence = dir->Sequence,
            MaxDifficulty = leveDir->MaxDifficulty,
            ClassJobLevel = leveDir->ClassJobLevel,
            EventItemId = dir->EventItemId,
            StartTs = dir->DirectorStartTimestamp,
            EndTs = dir->DirectorEndTimestamp,
        };
        snap.ToDoSequence = string.Join(",", found->ToDoSequence.ToArray());
        snap.ObjectiveIds = string.Join(",", found->ObjectiveIds.ToArray());
        var data = new StringBuilder();
        var leveData = found->LeveData;
        for (var i = 0; i < leveData.Length; i++)
        {
            ref var e = ref leveData[i];
            if (e.BNpcName == 0 && e.BaseID == 0 && e.ItemsInvolved == 0)
                continue;
            data.Append($"#{i}:bnpcName={e.BNpcName} base={e.BaseID} todoNum={e.ToDoNumberInvolved} enemyLv={e.EnemyLevel} item={e.ItemsInvolved}x{e.ItemsInvolvedQty} ");
        }
        snap.LeveData = data.ToString().TrimEnd();

        var todos = content->GetDirectorTodos();
        if (todos != null)
        {
            var sb = new StringBuilder();
            var count = Math.Min(todos->Count, 16);
            for (var i = 0; i < count; i++)
            {
                ref var t = ref (*todos)[i];
                if (!t.Enabled)
                    continue;
                sb.Append($"#{i}:{t.CurrentCount}/{t.NeededCount} type={t.Type} done={t.Complete} ");
            }
            snap.ToDos = sb.ToString().TrimEnd();
        }
        return snap;
    }

    /// <summary>每次呼叫都重掃物件表；回傳只含抄出來的值。</summary>
    public static List<MobSnap> ReadNearbyMobs(DirectorSnap? director, nint directorAddress, IEnumerable<LeveSlot> slots)
    {
        var result = new List<MobSnap>();
        var player = Svc.Objects.LocalPlayer;
        if (player == null)
            return result;
        var playerPos = player.Position;
        var playerEntity = player.EntityId;

        var leveNames = new HashSet<uint>();
        foreach (var s in slots)
            if (BattleLeveData.ById.TryGetValue(s.LeveId, out var row))
                foreach (var id in row.TargetNameIds)
                    leveNames.Add(id);

        foreach (var obj in Svc.Objects)
        {
            if (obj == null || obj.Address == 0)
                continue;
            var kind = obj.ObjectKind;
            var go = (GameObjectStruct*)obj.Address;
            if (kind == ObjectKind.EventObj)
            {
                if (go->EventId.ContentId != EventHandlerContent.BattleLeveDirector)
                    continue;
            }
            else if (kind != ObjectKind.BattleNpc)
                continue;
            var subKind = obj.SubKind;
            if (kind == ObjectKind.BattleNpc && (subKind == 2 || subKind == 3))
                continue;
            var distance = Vector3.Distance(playerPos, obj.Position);
            if (distance > MobRange)
                continue;

            var m = new MobSnap
            {
                EntityId = obj.EntityId,
                BaseId = obj.BaseId,
                Name = obj.Name.TextValue,
                NamePlateIconId = go->NamePlateIconId,
                Kind = kind,
                SubKind = subKind,
                OwnerId = obj.OwnerId,
                EventId = go->EventId.Id,
                HandlerIsDirector = directorAddress != 0 && (nint)go->EventHandler == directorAddress,
                Targetable = obj.IsTargetable,
                Dead = obj.IsDead,
                Distance = distance,
                Target = Relation(obj.TargetObjectId, playerEntity),
            };
            if (kind == ObjectKind.BattleNpc)
            {
                var c = (CharacterStruct*)go;
                m.NameId = c->NameId;
                m.DataIcon = c->CharacterData.Icon;
                m.InCombat = c->InCombat;
                m.Hostile = c->IsHostile;
                m.Battalion = c->CharacterData.Battalion;
                m.TagType = c->CharacterData.CombatTagType;
                m.Tagger = Relation(c->CharacterData.CombatTaggerId.Id, playerEntity);
                m.Hp = c->CharacterData.Health;
                m.MaxHp = c->CharacterData.MaxHealth;
                m.NameInLeve = leveNames.Contains(m.NameId) || (director != null && director.LeveData.Contains($"bnpcName={m.NameId} "));
            }
            result.Add(m);
        }
        result.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        return result;
    }

    private static string Relation(ulong objectId, uint playerEntity)
    {
        var low = (uint)objectId;
        if (objectId == 0 || low == 0xE0000000)
            return "無";
        if (low == playerEntity)
            return "自己";
        return $"其他(0x{objectId:X})";
    }

    private static void LogMobChanges(DirectorSnap? director, nint directorAddress, List<LeveSlot> slots)
    {
        var mobs = ReadNearbyMobs(director, directorAddress, slots);
        var seen = new HashSet<uint>();
        var lines = 0;
        var skipped = 0;
        foreach (var m in mobs)
        {
            seen.Add(m.EntityId);
            var sig = m.Signature;
            if (mobSigs.TryGetValue(m.EntityId, out var old) && old == sig)
                continue;
            if (lines >= MaxMobLinesPerScan)
            {
                skipped++;
                continue;
            }
            lines++;
            mobSigs[m.EntityId] = sig;
            Svc.Log.Information($"[ChilledLeves] 戰鬥理符診斷：附近 {(old == null ? "新" : "變")} 0x{m.EntityId:X8} 距離 {m.Distance:0.0} HP {m.Hp}/{m.MaxHp} target={m.Target} {sig}");
        }
        var gone = mobSigs.Keys.Where(k => !seen.Contains(k)).ToList();
        foreach (var k in gone)
            mobSigs.Remove(k);
        if (lines > 0 || skipped > 0)
        {
            var icons = string.Join(" ", mobs.GroupBy(m => m.NamePlateIconId).Select(g => $"{g.Key}×{g.Count()}"));
            Svc.Log.Information($"[ChilledLeves] 戰鬥理符診斷：附近摘要 共 {mobs.Count} 隻（本次記 {lines}、超量略過 {skipped}、離開 {gone.Count}）圖示分布 {icons}；EventHandler＝理符 director {mobs.Count(m => m.HandlerIsDirector)} 隻、名稱對上理符 {mobs.Count(m => m.NameInLeve)} 隻");
        }
    }

    private static void OnAddonPostSetup(AddonEvent type, AddonArgs args)
    {
        if (!active || addonLines >= MaxAddonLines)
            return;
        try
        {
            var name = args.AddonName;
            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon == null || string.IsNullOrEmpty(name))
                return;
            if (addonNamesSeen.Add(name))
            {
                addonLines++;
                Svc.Log.Information($"[ChilledLeves] 戰鬥理符診斷：視窗開啟「{name}」");
            }
            addonTextsPerName.TryGetValue(name, out var count);
            if (count >= MaxAddonTextsPerName)
                return;
            var text = ReadAddonText(addon);
            if (text.Length == 0 || !addonTextsLogged.Add($"{name}\n{text}"))
                return;
            addonTextsPerName[name] = count + 1;
            addonLines++;
            Svc.Log.Information($"[ChilledLeves] 戰鬥理符診斷：視窗「{name}」文字：{text}");
        }
        catch (Exception e)
        {
            if (!addonFailureLogged)
            {
                addonFailureLogged = true;
                Svc.Log.Information($"[ChilledLeves] 戰鬥理符診斷：讀視窗文字失敗，本次載入不再記這類錯誤：{e.GetType().Name}: {e.Message}");
            }
        }
    }

    /// <summary>任務欄文字只從 _ToDoList 視窗的文字節點讀（不讀 DirectorTodo 的字串）；讀不到回「?」。</summary>
    public static string ReadToDoListText()
    {
        if (!TryGetAddonByName<AtkUnitBase>("_ToDoList", out var addon) || !IsAddonReady(addon))
            return "?";
        var text = ReadAddonText(addon);
        return text.Length == 0 ? "?" : text;
    }

    /// <summary>AtkValues 的字串＋頂層與第一層元件的文字節點；有上界、只讀當下這一幀。</summary>
    private static string ReadAddonText(AtkUnitBase* addon)
    {
        var sb = new StringBuilder();
        var values = addon->AtkValues;
        var valueCount = Math.Min((int)addon->AtkValuesCount, 64);
        if (values != null)
        {
            for (var i = 0; i < valueCount && sb.Length < MaxAddonLineChars; i++)
            {
                var v = values + i;
                if (v->Type != ValueType.String && v->Type != ValueType.ManagedString && v->Type != ValueType.String8)
                    continue;
                var ptr = v->String.Value;
                if (ptr == null)
                    continue;
                var s = MemoryHelper.ReadSeStringNullTerminated((nint)ptr).TextValue.ReplaceLineEndings(" ").Trim();
                if (s.Length > 0)
                    sb.Append($"v{i}=「{s}」 ");
            }
        }
        var budget = 200;
        AppendTextNodes(&addon->UldManager, sb, 1, ref budget);
        var text = sb.ToString().TrimEnd();
        return text.Length > MaxAddonLineChars ? text[..MaxAddonLineChars] + "…" : text;
    }

    private static void AppendTextNodes(AtkUldManager* uld, StringBuilder sb, int depth, ref int budget)
    {
        if (uld == null || uld->NodeList == null)
            return;
        var n = Math.Min((int)uld->NodeListCount, 200);
        for (var i = 0; i < n && budget > 0 && sb.Length < MaxAddonLineChars; i++)
        {
            budget--;
            var node = uld->NodeList[i];
            if (node == null)
                continue;
            if (node->Type == NodeType.Text)
            {
                var t = MemoryHelper.ReadSeString(&((AtkTextNode*)node)->NodeText).TextValue.ReplaceLineEndings(" ").Trim();
                if (t.Length > 0)
                    sb.Append($"「{t}」 ");
            }
            else if (depth > 0 && (ushort)node->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)node)->Component;
                if (comp != null)
                    AppendTextNodes(&comp->UldManager, sb, depth - 1, ref budget);
            }
        }
    }
}

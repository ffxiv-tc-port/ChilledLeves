using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Textures;
using ECommons.Automation.NeoTaskManager;
using ECommons.DalamudServices.Legacy;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using ECommons.Reflection;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Application.Network.WorkDefinitions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.Interop;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ChilledLeves.Utilities;

public static unsafe class Utils
{
    #region Plugin/Ecoms stuff

    public static bool HasPlugin(string name) => DalamudReflector.TryGetDalamudPlugin(name, out _, false, true);
    public static void PluginVerbos(string message) => ECommons.Logging.PluginLog.Verbose(message);
    public static void PluginInfo(string message) => ECommons.Logging.PluginLog.Information(message);
    public static void PluginDebug(string message) => ECommons.Logging.PluginLog.Debug(message);
    internal static bool GenericThrottle => FrameThrottler.Throttle("AutoRetainerGenericThrottle", 10);
    /// <summary>NPC 互動後各步驟（接理符、離開委託人、交納）的設定：正常數秒～半分鐘，2 分鐘沒完成就停掉整個理符自動化。</summary>
    public static TaskManagerConfiguration DConfig => new(timeLimitMS: Scheduler.Handlers.StepTimeoutStop.LimitMS, abortOnTimeout: true)
    {
        OnTaskTimeout = Scheduler.Handlers.StepTimeoutStop.OnTimeout,
    };

    #endregion

    #region Player Information

    internal static unsafe float GetDistanceToPlayer(Vector3 v3) => Vector3.Distance(v3, Player.GameObject->Position);
    internal static unsafe float GetDistanceToPlayer(IGameObject gameObject) => GetDistanceToPlayer(gameObject.Position);
    public static uint GetClassJobId() => Svc.Objects.LocalPlayer!.ClassJob.RowId;
    // === ExpArrayIndex 邊界防護 ===
    // ClassJob 第 0 列(冒險者/ADV)的 ExpArrayIndex 是 -1,拿去索引 PlayerState 的
    // ClassJobLevels／ClassJobExperience 會擲 IndexOutOfRangeException。
    // 🔴 `?? 0` 擋不到:它只在「查無此列」時生效,列存在而 ExpArrayIndex 是 -1 會原樣穿過去。
    // 🔴 退回索引 0 也不是安全的預設 —— 第 0 格是格鬥士/武僧(PGL/MNK)的資料,因此一律回 0 表示「未知」。

    private static readonly HashSet<uint> LoggedBadExpArrayIndex = new();

    /// <summary>
    /// 檢查 <paramref name="expArrayIndex"/> 是否落在長度 <paramref name="arrayLength"/> 的
    /// 經驗值陣列範圍內。上下界都擋,長度取自陣列本身而不是寫死 35。
    /// </summary>
    /// <remarks>
    /// 同一個 ClassJob id 只寫一行 <c>Information</c>,之後靜默。
    /// 🔴 <c>PluginInfo</c> 的呼叫刻意放在鎖外(鎖內不做 I/O);
    /// 用 <c>Information</c> 而不是 <c>DuoLog</c>:後者每個等級都會無條件洗使用者的聊天視窗。
    /// </remarks>
    private static bool IsExpArrayIndexInRange(int expArrayIndex, int arrayLength, uint classJobId)
    {
        if (expArrayIndex >= 0 && expArrayIndex < arrayLength)
            return true;

        bool firstTime;
        lock (LoggedBadExpArrayIndex)
            firstTime = LoggedBadExpArrayIndex.Add(classJobId);

        if (firstTime)
            PluginInfo($"[ExpArrayIndex] ClassJob {classJobId} 的 ExpArrayIndex 是 {expArrayIndex}," +
                       $"不在 0..{arrayLength - 1} 內(冒險者/ADV 是 -1);以 0 表示未知。");

        return false;
    }

    public static unsafe int GetLevel(int expArrayIndex = -1)
    {
        // -1 同時是「用目前職業」的哨兵值,不是錯誤 —— 必須先解析完再檢查邊界。
        uint classJobId = 0;
        if (expArrayIndex == -1)
        {
            var classJob = Svc.Objects.LocalPlayer?.ClassJob;
            classJobId = classJob?.RowId ?? 0;
            expArrayIndex = classJob?.Value.ExpArrayIndex ?? -1;
        }

        PlayerState* playerState = &UIState.Instance()->PlayerState;
        var levels = playerState->ClassJobLevels;
        return IsExpArrayIndexInRange(expArrayIndex, levels.Length, classJobId) ? levels[expArrayIndex] : 0;
    }

    internal static unsafe short GetCurrentLevelFromSheet(Job? job = null)
    {
        uint classJobId = (uint)(job ?? (Player.Available ? Player.Object.GetJob() : 0));
        int expArrayIndex = Svc.Data.GetExcelSheet<ClassJob>().GetRowOrDefault(classJobId)?.ExpArrayIndex ?? -1;

        PlayerState* playerState = PlayerState.Instance();
        var levels = playerState->ClassJobLevels;
        return IsExpArrayIndexInRange(expArrayIndex, levels.Length, classJobId) ? levels[expArrayIndex] : (short)0;
    }

    public static unsafe float GetJobExp(uint classjob)
    {
        int expArrayIndex = GetRow<ClassJob>(classjob)?.ExpArrayIndex ?? -1;

        var experience = PlayerState.Instance()->ClassJobExperience;
        return IsExpArrayIndexInRange(expArrayIndex, experience.Length, classjob) ? experience[expArrayIndex] : 0f;
    }
    public static bool IsInZone(uint zoneID) => Svc.ClientState.TerritoryType == zoneID;
    public static uint CurrentTerritory() => GameMain.Instance()->CurrentTerritoryTypeId;
    public static bool IsBetweenAreas => Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51];

    public static bool PlayerNotBusy()
    {
        return Player.Available
               && Player.Object.CastActionId == 0
               && !IsOccupied()
               && !Svc.Condition[ConditionFlag.Jumping]
               && !Svc.Condition[ConditionFlag.Jumping61]
               && Player.Object.IsTargetable
               && !Player.IsAnimationLocked;
    }

    public static unsafe int GetItemCount(int itemID, bool includeHq = true)
        => includeHq ? InventoryManager.Instance()->GetInventoryItemCount((uint)itemID, true)
        + InventoryManager.Instance()->GetInventoryItemCount((uint)itemID) + InventoryManager.Instance()->GetInventoryItemCount((uint)itemID + 500_000)
        : InventoryManager.Instance()->GetInventoryItemCount((uint)itemID) + InventoryManager.Instance()->GetInventoryItemCount((uint)itemID + 500_000);

    public static unsafe void SetFlagForNPC(uint teri, float x, float y)
    {
        var terSheet = Svc.Data.GetExcelSheet<TerritoryType>();
        var mapId = terSheet.GetRow(teri).Map.Value.RowId;

        // 🔴 AgentMap.Instance() 兩種失效模式(回 null／擲 InvalidOperationException)都由 AgentMapOrNull 收成 null;
        //    裸解參考 null 原生指標是攔不到的 AccessViolationException ⇒ 只能事前判空。
        //    這裡由 UI 按鈕觸發(低頻),所以判空後寫 Information 讓使用者回報得出來。
        var agent = AgentMapOrNull();
        if (agent == null)
        {
            ECommons.DalamudServices.Svc.Log.Information("[ChilledLeves] AgentMap 尚未就緒,本次插旗略過。");
            return;
        }

        agent->FlagMarkerCount = 0;
        agent->SetFlagMapMarker(teri, mapId, x, y);
        agent->OpenMapByMapId(mapId, territoryId: teri);
    }

    /// <summary>
    /// 取不到 AgentMap 時回 0。呼叫端(除錯視窗)必須把 0 顯示成「?」而不是畫成地圖 0,
    /// 否則「不知道」會被誤讀成「地圖是 0」。
    /// </summary>
    public static unsafe uint CurrentMap()
    {
        var agent = AgentMapOrNull();
        return agent == null ? 0u : agent->CurrentMapId;
    }

    /// <summary>
    /// 把 <c>AgentMap.Instance()</c> 的兩種失效模式(回 null／擲 InvalidOperationException)
    /// 統一成「回 null」,呼叫端一律判空就正確,不必知道底層屬於哪一類。
    /// </summary>
    private static unsafe AgentMap* AgentMapOrNull()
    {
        try
        {
            return AgentMap.Instance();
        }
        catch
        {
            return null;
        }
    }


    #endregion

    #region Target Information

    internal static bool? TargetgameObject(IGameObject? gameObject)
    {
        var x = gameObject;
        // 目標已消失(重查不到)時直接中止,不要沿用舊值。
        if (x == null)
            return true;

        if (Svc.Targets.Target != null && Svc.Targets.Target.BaseId == x.BaseId)
            return true;

        if (!IsOccupied())
        {
            if (x != null)
            {
                if (EzThrottler.Throttle($"Throttle Targeting {x.BaseId}"))
                {
                    Svc.Targets.SetTarget(x);
                    ECommons.Logging.PluginLog.Information($"Setting the target to {x.BaseId}");
                }
            }
        }
        return false;
    }
    internal static bool TryGetObjectByDataId(ulong dataId, out IGameObject? gameObject) => (gameObject = Svc.Objects.OrderBy(GetDistanceToPlayer).FirstOrDefault(x => x.BaseId == dataId)) != null;

    // ⚠️ 不要把 IGameObject 捕獲進 TaskManager 的閉包跨幀用。
    // 物件表交回的 IGameObject 是共用包裝,跨幀持有會靜默換人或懸空,
    // 而 IGameObject.IsValid() 只檢查「玩家有沒有登入」、完全不驗證位址。
    // 排隊中的後續任務是在「後面的幀」才執行的。
    // 正解:閉包只捕獲 GameObjectId,每個任務執行時才重查物件表。
    internal static bool TryGetObjectIdByDataId(ulong dataId, out ulong? objectId)
    {
        // 線性找最近的那一個（同距離取先出現的，與原本穩定排序後取第一個相同），不再對整個物件表排序。
        objectId = null;
        var best = float.MaxValue;
        foreach (var obj in Svc.Objects)
        {
            if (obj.BaseId != dataId)
                continue;
            var d = GetDistanceToPlayer(obj);
            if (objectId == null || d < best)
            {
                best = d;
                objectId = obj.GameObjectId;
            }
        }
        return objectId != null;
    }

    internal static IGameObject? ResolveObject(ulong? objectId) => objectId is null ? null : Svc.Objects.SearchById(objectId.Value);
    internal static unsafe void InteractWithObject(IGameObject? gameObject)
    {
        try
        {
            if (gameObject == null || !gameObject.IsTargetable)
                return;
            var gameObjectPointer = (GameObject*)gameObject.Address;
            TargetSystem.Instance()->InteractWithObject(gameObjectPointer, false);
        }
        catch (Exception ex)
        {
            Svc.Log.Info($"InteractWithObject: Exception: {ex}");
        }
    }

    #endregion

    #region Node Visibility / Text

    public static unsafe bool IsNodeVisible(string addonName, params int[] ids)
    {
        var ptr = Svc.GameGui.GetAddonByName(addonName, 1);
        if (ptr == nint.Zero)
            return false;

        var addon = (AtkUnitBase*)ptr.Address;
        var node = GetNodeByIDChain(addon->GetRootNode(), ids);
        return node != null && node->IsVisible();
    }

    /// <summary>
    /// AddonName is the name of the Window itself
    /// nodeNumbers are IN the Node List section, and they're the first [#] in the brackets
    /// Need to go down through each Nodelist Tree...
    /// </summary>
    /// <param name="addonName"></param>
    /// <param name="nodeNumbers"></param>
    /// <returns></returns>
    public static unsafe string GetNodeText(string addonName, params int[] nodeNumbers)
    {
        // NodeList 索引越界、((AtkComponentNode*)node)->Component 為 null 都是
        // AccessViolationException 入口(try/catch 攔不到)。
        // GetCallback 會用 i = 1..17 走訪 SelectIconString，實際項目較少時就會越界。
        // 任何一層取不到就回空字串 —— 對呼叫端而言等同「這次沒讀到」，不會誤判成某個名稱。
        var ptr = Svc.GameGui.GetAddonByName(addonName, 1);
        if (ptr.Address == nint.Zero)
            return string.Empty;

        var addon = (AtkUnitBase*)ptr.Address;
        if (addon->UldManager.NodeList == null || addon->UldManager.NodeListCount == 0)
            return string.Empty;

        var uld = addon->UldManager;
        AtkResNode* node = null;

        for (var i = 0; i < nodeNumbers.Length; i++)
        {
            var nodeNumber = nodeNumbers[i];

            if (nodeNumber < 0 || nodeNumber >= uld.NodeListCount)
                return string.Empty;

            node = uld.NodeList[nodeNumber];
            if (node == null)
                return string.Empty;

            // More nodes to traverse
            if (i < nodeNumbers.Length - 1)
            {
                if (node->Type != NodeType.Component)
                    return string.Empty;

                var component = ((AtkComponentNode*)node)->Component;
                if (component == null ||
                    component->UldManager.NodeList == null ||
                    component->UldManager.NodeListCount == 0)
                    return string.Empty;

                uld = component->UldManager;
            }
        }

        if (node == null)
            return string.Empty;

        if (node->Type == NodeType.Counter)
            return ((AtkCounterNode*)node)->NodeText.ToString();

        var textNode = (AtkTextNode*)node;
        return textNode->NodeText.GetText();
    }
    private static unsafe AtkResNode* GetNodeByIDChain(AtkResNode* node, params int[] ids)
    {
        if (node == null || ids.Length <= 0)
            return null;

        if (node->NodeId == ids[0])
        {
            if (ids.Length == 1)
                return node;

            var newList = new List<int>(ids);
            newList.RemoveAt(0);

            var childNode = node->ChildNode;
            if (childNode != null)
                return GetNodeByIDChain(childNode, [.. newList]);

            if ((int)node->Type >= 1000)
            {
                // Component 是指標欄位，元件尚未建立完成時為 null；
                // NodeList 也可能是空的。兩者不擋都會 AccessViolationException。
                var componentNode = node->GetAsAtkComponentNode();
                if (componentNode == null)
                    return null;

                var component = componentNode->Component;
                if (component == null)
                    return null;

                var uldManager = component->UldManager;
                if (uldManager.NodeList == null || uldManager.NodeListCount == 0)
                    return null;

                childNode = uldManager.NodeList[0];
                return childNode == null ? null : GetNodeByIDChain(childNode, [.. newList]);
            }

            return null;
        }

        //check siblings
        var sibNode = node->PrevSiblingNode;
        return sibNode != null ? GetNodeByIDChain(sibNode, ids) : null;
    }
    public static bool IsAddonActive(string AddonName) // Used to see if the addon is active/ready to be fired on
    {
        // RaptureAtkUnitManager.Instance() 經 RaptureAtkModule 走 UIModule，UI 尚未建立時回 null。
        // 取不到就當作 addon 不存在——與下面 addon == null 完全相同的失敗形式。
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
            return false;

        var addon = manager->GetAddonByName(AddonName);
        return addon != null && addon->IsVisible && addon->IsReady;
    }


    /// <summary>交納清單讀得到項目，但沒有這張理符。</summary>
    public const int CallbackNotListed = -1;
    /// <summary>這一刻一個項目都讀不到（例如清單還沒填好），下一次再讀。</summary>
    public const int CallbackUnreadable = -2;
    /// <summary>清單裡有兩項以上同名（同名的兩張理符都接了），分不出哪一項是這張。</summary>
    public const int CallbackAmbiguous = -3;

    /// <returns>SelectIconString 的選項索引；比不到一律回負值，呼叫端不可拿負值去按。</returns>
    /// <param name="readEntries">非 null 時收集這次讀到的項目文字，給診斷用。</param>
    public static int GetCallback(string questName, List<string>? readEntries = null)
    {
        // 與 GrabLeve 比對委託人清單用同一套規則。
        var compareInfo = CultureInfo.InvariantCulture.CompareInfo;
        const CompareOptions compareOptions = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        var readAny = false;
        var found = -1;
        var matches = 0;

        for (int i = 1; i < 18; i++)
        {
            string CurrentText = GetNodeText("SelectIconString", 2, i, 4);
            if (string.IsNullOrEmpty(CurrentText))
                continue;

            readAny = true;
            readEntries?.Add(CurrentText);
            if (!string.IsNullOrEmpty(questName) && compareInfo.Compare(CurrentText, questName, compareOptions) == 0)
            {
                if (matches++ == 0)
                    found = i - 1;
            }
        }

        // 交納清單只有名稱可比：同名兩項時取第一項可能交錯張，寧可不按。
        if (matches > 1)
            return CallbackAmbiguous;
        if (found >= 0)
        {
            if (LogGate.VerboseEnabled)
                PluginVerbos($"Callback number is: {found}");
            return found;
        }
        return readAny ? CallbackNotListed : CallbackUnreadable;
    }

    #endregion

    #region Leve Utilities

    // LeveDictionary 只增不減 ⇒ 筆數變了才重建索引。下列三個欄位只在框架執行緒碰。
    private static Dictionary<string, List<LeveNameMatch.Row>>? leveNameIndex;
    private static int leveNameIndexCount = -1;
    private static readonly HashSet<string> loggedSharedLeveNames = new();

    private static Dictionary<string, List<LeveNameMatch.Row>> LeveNameIndex
    {
        get
        {
            if (leveNameIndex == null || leveNameIndexCount != LeveDictionary.Count)
            {
                leveNameIndex = LeveNameMatch.BuildIndex(
                    LeveDictionary.Select(kv => new LeveNameMatch.Row(kv.Key, kv.Value.LeveName, kv.Value.Level)));
                leveNameIndexCount = LeveDictionary.Count;
            }
            return leveNameIndex;
        }
    }

    /// <summary>
    /// 委託人清單上的一列（名稱＋等級文字）對回理符 ID；同名時優先選 <paramref name="npcId"/> 發的、再看等級。
    /// 回 0＝不是插件認得的理符，或同名分不出（後者每個名稱只記一次 Information）。只在框架執行緒呼叫。
    /// </summary>
    public static uint ResolveListedLeveId(string shownName, string? shownLevel, uint npcId)
    {
        var vendorIds = npcId != 0 && LeveVendor.TryGetValue(npcId, out var ids) ? ids : null;
        var id = LeveNameMatch.Pick(LeveNameIndex, shownName, shownLevel, vendorIds, out var matches);
        if (id == 0 && matches > 1 && loggedSharedLeveNames.Add(shownName))
            PluginInfo($"[ChilledLeves] 理符「{shownName}」（清單等級「{shownLevel}」）有 {matches} 張同名，分不出是哪一張，這一列不處理。");
        return id;
    }

    /// <summary>這個名稱是否有兩張以上的理符共用（只顯示名稱的畫面，例如任務詳情，就分不出是哪一張）。</summary>
    public static bool IsSharedLeveName(string name)
        => LeveNameIndex.TryGetValue(name, out var same) && same.Count > 1;

    public static void PopulateDictionary()
    {
        var sheet = Svc.Data.GetExcelSheet<Leve>();
        var CraftLeveSheet = Svc.Data.GetExcelSheet<CraftLeve>();
        var itemSheet = Svc.Data.GetExcelSheet<Item>();
        var assignmentSheet = Svc.Data.GetExcelSheet<LeveAssignmentType>();

        if (sheet != null)
        {
            // Checking the Leve sheet (grabbed above) and just making it a lot more shortform
            foreach (var row in sheet)
            {
                // Tells us what the leve number is. This is currently the row that it's *-also-* tied to. 
                // Can't wait for square to bite me in the ass for this later
                uint leveNumber = row.RowId;

                // Checking the Jobtype, this is a very small number 
                uint leveJob = row.LeveAssignmentType.Value.RowId;
                Job ecomJob = 0;

                ecomJob = EcomJobFinder(leveJob);

                if (!CraftFisherJobs.Contains(leveJob))
                {
                    continue;
                }

                // grabbing the job Icon here and putting it into the dictionary.
                // That way I can just pull it from the key itself
                string leveType = Svc.Data.GetExcelSheet<LeveAssignmentType>().GetRow(leveJob).Name.ToString();
                foreach (var row2 in assignmentSheet)
                {
                    if (row2.Name != "" && row2.Icon is { } leveJobIcon)
                    {
                        if (Svc.Texture.TryGetFromGameIcon(leveJobIcon, out var texture2))
                        {
                            if (!LeveTypeDict.ContainsKey(row2.RowId))
                            {
                                LeveTypeDict[row2.RowId] = new LeveType
                                {
                                    AssignmentIcon = texture2,
                                    LeveClassType = row2.Name.ToString(),
                                };
                            }
                        }
                    }
                }
                // Name of the leve that you're grabbing
                string leveName = row.Name.ToString();
                leveName = leveName.Replace("<nbsp>", " ");
                leveName = leveName.Replace("<->", "");

                uint leveLevel = row.ClassJobLevel;
                int expReward = row.ExpReward.ToInt();
                int gilReward = row.GilReward.ToInt();

                int AllowanceCost = row.AllowanceCost.ToInt();

                // Amount to run, this is always 0 upon initializing
                // Mainly there to be an input for users later
                int amount = 0;

                // The questID of the leve. Need this for another sheet but also, might be useful to check progress of other quest...
                uint questID = row.DataId.RowId;

                uint leveVendor = LeveVendor.FirstOrDefault(pair => pair.Value.Contains(leveNumber)).Key;
                string vendorName = LeveNPCDict[leveVendor].Name;

                // Leve Turnin Vendor, I actually forgot to include this upon loading :catlay:
                uint leveClientId = row.LeveClient.Value.RowId;
                uint turninNpcId = TurninNpcId(leveClientId, JobType: leveJob);

                if (CraftFisherJobs.Contains(leveJob))
                {
                    // Item Id of the items being turned in. This is only really useful for crafters right now
                    uint itemID = CraftLeveSheet.GetRow(questID).Item[0].Value.RowId;
                    // Item Name itself for the turnin. Ideally this is going to be language based... fingers crossed
                    string itemName = itemSheet.GetRow(itemID).Name.ToString();

                    // Item Icon, storing this because don't wanna have to draw the sheet every frame and then pull it from the sheet
                    ISharedImmediateTexture? itemIcon = null;
                    if (GetRow<Item>(itemID).Value.Icon is { } icon)
                    {
                        int icon2 = icon;
                        if (Svc.Texture.TryGetFromGameIcon(icon2, out var texture2))
                            itemIcon = texture2;
                    }

                    // Amount of times you can turn the leve in (aka repeat amount)
                    // if it's 0, then it doesn't repeat at all (making it one to show you only do it once
                    // 2 = 3 because haha binary numbers
                    // +5 is the largescale leves in HW, need to confirm this later if this number is correct (things to do after)
                    int leveRepeat = CraftLeveSheet.GetRow(questID).Repeats.ToInt();
                    leveRepeat = leveRepeat + 1;

                    // Amount of items necessary for turnin
                    // Getting this by first getting the amount of possible amount of loops/repeats you do
                    int turninAmount = 0;
                    for (int x = 0; x < 3; x++)
                    {
                        turninAmount = turninAmount + CraftLeveSheet.GetRow(questID).ItemCount[x].ToInt();
                    }
                    turninAmount = turninAmount * leveRepeat;

                    // Testing this to see if I can grab upon loading the sheet up to save frames...
                    int currentlyHave = GetItemCount(itemID.ToInt());

                    if (!CraftDictionary.ContainsKey(leveNumber) && CraftFisherJobs.Contains(leveJob))
                    {
                        CraftDictionary[leveNumber] = new CraftDataDict
                        {
                            // Crafting Specific
                            LeveTurninVendorID = turninNpcId,
                            RepeatAmount = leveRepeat,
                            ItemID = itemID,
                            ItemName = itemName,
                            ItemIcon = itemIcon,
                            TurninAmount = turninAmount,
                            CurrentItemAmount = currentlyHave,
                        };
                    }
                }

                int priority = 0;

                // Ensure the leveJobType is valid before inserting
                if (!LeveDictionary.ContainsKey(leveNumber))
                {
                    LeveDictionary[leveNumber] = new LeveDataDict
                    {
                        Amount = amount,
                        LeveName = leveName,
                        JobAssignmentType = leveJob,
                        EcomJob = ecomJob,
                        Level = leveLevel,
                        QuestID = questID,
                        ExpReward = expReward,
                        GilReward = gilReward,
                        LeveVendorID = leveVendor,
                        LeveVendorName = vendorName,
                        AllowanceCost = AllowanceCost,

                        // Gathering Specific, but can be applied to all
                        Priority = priority,
                    };
                }
            }
        }

        for (int i = 0; i < GreyIconList.Count; i++)
        {
            int slot = i + 2;
            int iconId = GreyIconList[i];

            if (Svc.Texture.TryGetFromGameIcon(iconId, out var texture))
            {
                if (!GreyTexture.ContainsKey((uint)slot))
                {
                    GreyTexture.Add((uint)slot, texture);
                }
            }
        }

        for (int i = 0; i < LeveStatus.Count; i++)
        {
            int iconId = LeveStatus[i];

            if (Svc.Texture.TryGetFromGameIcon(iconId, out var texture))
            {
                if (!LeveStatusDict.ContainsKey((uint)i))
                {
                    LeveStatusDict.Add((uint)i, texture);
                }
            }
        }

        // C.workList and C.LevePriority are persisted config and can outlive the dictionaries built from the sheet
        // (a patch changing a row's LeveAssignmentType, a hand-edited or shared config file). Their consumers index
        // LeveDictionary/CraftDictionary directly, so drop the unresolvable entries once, here - otherwise the first
        // stale key surfaces as a KeyNotFoundException inside a draw loop or a scheduler task.
        // Only the in-memory copy is pruned; the file on disk is left alone until the user saves.
        var staleWork = C.workList.RemoveAll(e => !LeveDictionary.ContainsKey(e.LeveID) || !CraftDictionary.ContainsKey(e.LeveID));
        if (staleWork > 0)
            ECommons.Logging.PluginLog.Warning($"Dropped {staleWork} worklist entry/entries referencing leves that are not available on this client.");

        foreach (var staleKey in C.LevePriority.Keys.Where(k => !LeveDictionary.ContainsKey(k)).ToList())
            C.LevePriority.Remove(staleKey);

        foreach (var leveId in C.LevePriority)
        {
            if (LeveDictionary.TryGetValue(leveId.Key, out var leveData))
                leveData.Priority = leveId.Value;
        }
    }

    public static Job EcomJobFinder(uint leveJob)
    {
        Job ecomJob = 0;

        if (leveJob == 2) // Miner
            ecomJob = (Job)16;
        else if (leveJob == 3) // BTN
            ecomJob = (Job)17;
        else if (leveJob == 4) // FSH
            ecomJob = (Job)18;
        else if (leveJob == 5) // CRP
            ecomJob = (Job)8;
        else if (leveJob == 6) // BSM
            ecomJob = (Job)9;
        else if (leveJob == 7) // ARM
            ecomJob = (Job)10;
        else if (leveJob == 8) // GSM
            ecomJob = (Job)11;
        else if (leveJob == 9) // LTW
            ecomJob = (Job)12;
        else if (leveJob == 10) // WVR
            ecomJob = (Job)13;
        else if (leveJob == 11) // ALC
            ecomJob = (Job)14;
        else if (leveJob == 12) // CUL
            ecomJob = (Job)15;

        return ecomJob;
    }

    public static uint TurninNpcId(uint leveClient, uint JobType = 0)
    {
        uint NPCID = 0;
        if (leveClient == 5)
        {
            // Central Shroud, Audrie
            NPCID = 1001218;
        }
        else if (leveClient == 7)
        {
            // East Shroud, Ayled
            NPCID = 1001219;
        }
        else if (leveClient == 9)
        {
            // New Gridania, Maisenta
            NPCID = 1001276;
        }
        else if (leveClient == 13)
        {
            // South Shroud, Juliembert
            NPCID = 1001220;
        }
        else if (leveClient == 19)
        {
            // Central Shroud, Lanverlais
            NPCID = 1001868;
        }
        else if (leveClient == 113)
        {
            // Eastern La Noscea, Ririphon
            NPCID = 1004345;
        }
        else if (leveClient == 114)
        {
            // Limsa Lominsa Lower Decks, Bango Zango
            NPCID = 1001787;
        }
        else if (leveClient == 115)
        {
            // Lower La Noscea, Zwynwyda
            NPCID = 1004343;
        }
        else if (leveClient == 116)
        {
            // Western La Noscea, Fewon Bulion
            NPCID = 1001790;
        }
        else if (leveClient == 117)
        {
            // Western la Noscea, H'rhanbolo
            NPCID = 1001793;
        }
        else if (leveClient == 118)
        {
            // Ul'dah - Steps of Nald, Roarich
            NPCID = 1004417;
        }
        else if (leveClient == 119)
        {
            // Western Thanalan, Gigiyon
            NPCID = 1003889;
        }
        else if (leveClient == 120)
        {
            // Western Thanalan, Mimina
            NPCID = 1001798;
        }
        else if (leveClient == 121)
        {
            // Easter Thanalan, Frediswitha
            NPCID = 1001801;
        }
        else if (leveClient == 122)
        {
            // Coethras Central Highlands, Vivenne
            NPCID = 1002385;
        }
        else if (leveClient == 123)
        {
            // Coethras Central Highlands, Lanquairt
            NPCID = 1002402;
        }
        else if (leveClient == 124)
        {
            // Mor Dhona, Syele
            NPCID = 1004349;
        }
        else if (leveClient == 141)
        {
            // Unsynwilf, Upper Limsa
            NPCID = 1007060;
        }
        else if (leveClient == 142)
        {
            // Q'molosi, Western La Noscea, Swiftperch
            NPCID = 1007061;
        }
        else if (leveClient == 143)
        {
            // Fupepe, Western La Noscea, Aleport
            NPCID = 1007062;
        }
        else if (leveClient == 144)
        {
            // Daca jinjahl
            NPCID = 1007063;
        }
        else if (leveClient == 145)
        {
            // F'abodji, Eastern La Noscea
            NPCID = 1007064;
        }
        else if (leveClient == 146)
        {
            // Coerthas Central Highlands, SE corner
            NPCID = 1007065;
        }
        else if (leveClient == 147)
        {
            // Louviaune, Coerthas Central Highlands, NW corner
            NPCID = 1007066;
        }
        else if (leveClient == 148)
        {
            NPCID = 1007067;
        }
        else if (IshgardTurnin.Contains(leveClient))
        {
            if (JobType == 4)
                NPCID = 1011210; // Cesteline
            else
                NPCID = 1011209; // Fionnuala
        }
        else if (KuganeTurnin.Contains(leveClient))
        {
            if (JobType == 4)
                NPCID = 1018999; // Geimrael
            else
                NPCID = 1018998; // Chantine
        }
        else if (CrystariumTurnin.Contains(leveClient))
        {
            if (JobType == 4)
                NPCID = 1027849; // Shue-Hann
            else
                NPCID = 1027848; // Moyce
        }
        else if (SharlayanTurnin.Contains(leveClient))
        {
            if (JobType == 4)
                NPCID = 1037265; // Wurtwyb
            else
                NPCID = 1037264; // Ahldiyrn
        }
        else if (TuliyoliTurnin.Contains(leveClient))
        {
            if (JobType == 4)
                NPCID = 1048392;
            else 
                NPCID = 1048391;
        }

        return NPCID;
    }

    public static string NPCName(uint NpcID)
    {
        var NPCSheet = Svc.Data.GetExcelSheet<ENpcResident>();
        return NPCSheet.GetRow(NpcID).Singular.ToString();
    }

    public static string ZoneName(uint ZoneID)
    {
        var TerritorySheet = Svc.Data.GetExcelSheet<TerritoryType>();
        return TerritorySheet.GetRow(ZoneID)!.PlaceName.Value.Name.ToString() ?? "n/a";
    }

    #endregion

    #region Leve Information

    public static unsafe int Allowances => QuestManager.Instance()->NumLeveAllowances;
    public static unsafe TimeSpan NextAllowances => QuestManager.GetNextLeveAllowancesDateTime() - DateTime.Now;

    public static unsafe LeveWork* GetLeveWork(uint leveId)
    {
        var leveQuests = QuestManager.Instance()->LeveQuests;

        for (var i = 0; i < leveQuests.Length; i++)
        {
            if (leveQuests[i].LeveId == (ushort)leveId)
            {
                return leveQuests.GetPointer(i);
            }
        }

        return null;
    }

    public static unsafe bool IsStarted(uint leveId)
    {
        var leveWork = GetLeveWork((ushort)leveId);
        if (leveWork == null)
            return false;

        return leveWork->Sequence == 1 && leveWork->ClearClass != 0;
    }

    public static unsafe bool IsComplete(uint leveID)
        => QuestManager.Instance()->IsLevequestComplete((ushort)leveID);

    public static unsafe bool IsMSQComplete(uint questID)
        => QuestManager.IsQuestComplete((ushort)questID);

    // 排程與任務每幀呼叫好幾次：直接掃 LeveQuests，不經 GetActiveLeveIds 每次新建 HashSet。0 不算已接（與集合版相同）。
    public static unsafe bool IsAccepted(uint leveID)
    {
        var id = (ushort)leveID;
        if (id == 0)
            return false;
        foreach (ref var entry in QuestManager.Instance()->LeveQuests)
        {
            if (entry.LeveId == id)
                return true;
        }
        return false;
    }

    public static unsafe IEnumerable<ushort> GetActiveLeveIds()
    {
        var leveIds = new HashSet<ushort>();

        foreach (ref var entry in QuestManager.Instance()->LeveQuests)
        {
            if (entry.LeveId != 0)
                leveIds.Add(entry.LeveId);
        }

        return leveIds;
    }

    /// <summary>已接理符的張數（不同 ID 各算一次，與 <see cref="GetActiveLeveIds"/> 的筆數相同），不配置。</summary>
    public static unsafe int GetNumAcceptedLeveQuests()
    {
        var quests = QuestManager.Instance()->LeveQuests;
        var count = 0;
        for (var i = 0; i < quests.Length; i++)
        {
            var id = quests[i].LeveId;
            if (id == 0)
                continue;
            var seen = false;
            for (var j = 0; j < i && !seen; j++)
                seen = quests[j].LeveId == id;
            if (!seen)
                count++;
        }
        return count;
    }

    public static int CallbackSelect(int level)
    {
        if (level < 60)
            return 2;
        else
            return 1;
    }

    public static bool BothQuest()
    {
        bool LimsaLeveNPC = IsMSQComplete(66005); // Just Deserts
        bool UlDahLeveNPC = IsMSQComplete(65856); // Way down in the hole
        bool GridaniaNPC = IsMSQComplete(65665); // Spirithold Broken

        if (LimsaLeveNPC)
            return LevesofSwiftperch;
        else if (UlDahLeveNPC)
            return LevesofHorizon;
        else if (GridaniaNPC)
            return LevesofBentbranch;
        else
            return false;
    }

    public static bool HeistLevesUnlocked()
    {
        return BothQuest() && (IsMSQComplete(SimplyTheHestGridania) || IsMSQComplete(SimplyTheHestLimsa) || IsMSQComplete(SimplyTheHestUldah));
    }

    public static bool CanDoLeves(uint QuestRequired)
    {
        return (BothQuest() && IsMSQComplete(QuestRequired));
    }

    public static bool QuestChecker(uint QuestRequired)
    {
        bool quest = false;

        if (QuestRequired == 0)
        {
            quest = BothQuest();
        }
        else if (QuestRequired == 1)
        {
            quest = HeistLevesUnlocked();
        }

        return quest;
    }

    public static void FancyCheckmark(bool enabled)
    {
        float columnWidth = ImGui.GetColumnWidth();  // Get column width
        float rowHeight = ImGui.GetTextLineHeightWithSpacing();  // Get row height

        Vector2 iconSize = ImGui.CalcTextSize($"{FontAwesome.Cross}"); // Get icon size
        float iconWidth = iconSize.X;
        float iconHeight = iconSize.Y;

        float cursorX = ImGui.GetCursorPosX() + (columnWidth - iconWidth) * 0.5f;
        float cursorY = ImGui.GetCursorPosY() + (rowHeight - iconHeight) * 0.5f;

        cursorX = Math.Max(cursorX, ImGui.GetCursorPosX()); // Prevent negative padding
        cursorY = Math.Max(cursorY, ImGui.GetCursorPosY());

        ImGui.SetCursorPos(new Vector2(cursorX, cursorY));

        if (!enabled)
        {
            FontAwesome.Print(ImGuiColors.DalamudRed, FontAwesome.Cross);
        }
        else if (enabled)
        {
            FontAwesome.Print(ImGuiColors.HealerGreen, FontAwesome.Check);
        }
    }

    private static (uint Npc, uint ClassType, int DictCount)? selectedLevesKey;

    /// <summary>依 <c>C.SelectedNpcId</c>／<c>C.ClassJobType</c> 重算 <see cref="Data.SelectedLeves"/>（順序同 LeveDictionary）；條件沒變就不重算。</summary>
    /// <remarks>排程與採集視窗共用：排程每次決策前自己算，不靠視窗每幀重建（視窗沒開或彈窗開著時舊做法會讓它是空的）。只在框架執行緒呼叫。</remarks>
    public static void RefreshSelectedLeves()
    {
        var key = (C.SelectedNpcId, C.ClassJobType, LeveDictionary.Count);
        if (selectedLevesKey == key)
            return;
        selectedLevesKey = key;
        SelectedLeves.Clear();
        foreach (var kdp in LeveDictionary)
        {
            if (kdp.Value.LeveVendorID == C.SelectedNpcId && kdp.Value.JobAssignmentType == C.ClassJobType)
                SelectedLeves.Add(kdp.Key);
        }
    }

    public static uint HasAcceptedLeve()
    {
        uint returnLeveId = 0;

        foreach (var leve in SelectedLeves)
        {
            var itemId = CraftDictionary[leve].ItemID;
            var currentAmount = GetItemCount((int)itemId);
            var turninAmount = CraftDictionary[leve].TurninAmount;


            if (IsAccepted(leve) && currentAmount >= turninAmount)
            {
                returnLeveId = leve;
                break;
            }
        }

        return returnLeveId;
    }

    public static bool AllCompleted()
    {
        bool allCompleted = true;

        foreach (var leve in SelectedLeves)
        {
            allCompleted &= IsComplete(leve);
        }

        return allCompleted;
    }

    #endregion

    #region Artisan Export

    public static void ExportSelectedListToTC()
    {
        string baseUrl = "https://ffxivteamcraft.com/import/";
        string exportItems = "";

        foreach (var leveEntry in C.workList)
        {
            var LeveId = leveEntry.LeveID;

            if (!CraftDictionary.ContainsKey(LeveId))
                continue;

            var itemAmount = CraftDictionary[LeveId].TurninAmount;

            var InputAmount = leveEntry.InputValue;
            var AmountNeeded = InputAmount * itemAmount;

            var ItemId = CraftDictionary[LeveId].ItemID;

            exportItems += $"{ItemId},null,{AmountNeeded};";
        }

        exportItems = exportItems.TrimEnd(';');

        var plainTextBytes = Encoding.UTF8.GetBytes(exportItems);
        string base64 = Convert.ToBase64String(plainTextBytes);

        Svc.Log.Debug($"{baseUrl}{base64}");
        ImGui.SetClipboardText($"{baseUrl}{base64}");
        Notify.Success("Link copied to clipboard".Loc());
    }

    public static Dictionary<uint, int> AllItems = new();
    public static Dictionary<uint, int> ArtisanPreCrafts = new();
    public static Dictionary<uint, int> ArtisanFinalCrafts = new();

    public static void ExportPreCrafts()
    {
        var LeveSheet = Svc.Data.GetExcelSheet<Leve>();
        var RecipeSheet = Svc.Data.GetExcelSheet<Recipe>();

        foreach (var LeveEntry in C.workList)
        {
            var LeveId = LeveEntry.LeveID;
            if (!CraftDictionary.ContainsKey(LeveId))
                continue;

            var ItemId = CraftDictionary[LeveId].ItemID;
            CheckItems(ItemId, LeveEntry.InputValue, RecipeSheet);

            var RecipeRow = RecipeSheet.FirstOrDefault(r => r.ItemResult.Value.RowId == ItemId);

            if (ArtisanFinalCrafts.ContainsKey(ItemId))
                ArtisanFinalCrafts[ItemId] += LeveEntry.InputValue * RecipeRow.AmountResult.ToInt();
            else
                ArtisanFinalCrafts.Add(ItemId, (LeveEntry.InputValue * RecipeRow.AmountResult.ToInt()));
        }

        // Now break down all ingredients recursively
        foreach (var kvp in AllItems)
        {
            var itemSearch = RecipeSheet.FirstOrDefault(r => r.ItemResult.Value.RowId == kvp.Key);
            if (itemSearch.RowId != 0)
            {
                var itemId = kvp.Key;
                var amount = kvp.Value;

                if (!ArtisanPreCrafts.ContainsKey(itemId))
                    ArtisanPreCrafts.Add(itemId, amount);
            }
        }

        string preCrafts = "Pre crafts :\n";

        foreach (var kvp in ArtisanPreCrafts)
        {
            var itemId = kvp.Key;
            var itemName = Svc.Data.GetExcelSheet<Item>().GetRow(itemId).Name.ToString();
            var amount = kvp.Value;

            string temp = $"{amount}x {itemName}\n";
            preCrafts += temp;
        }

        ImGui.SetClipboardText(preCrafts);
    }

    internal static void CheckItems(uint itemId, int runAmount, ExcelSheet<Recipe> RecipeSheet)
    {
        var recipe = RecipeSheet.FirstOrDefault(r => r.ItemResult.Value.RowId == itemId);
        if (recipe.RowId == 0)
            return; // Not a craftable item; likely a raw mat

        for (int i = 0; i < 6; i++)
        {
            PluginDebug($"Ingrediant[{i}]");

            // Checks to see if the ingrediant is valid
            var ingrediant = recipe.Ingredient[i].Value.RowId;
            if (ingrediant == 0)
                continue;

            var amount = recipe.AmountIngredient[i].ToInt() * runAmount;

            if (AllItems.ContainsKey(ingrediant))
            {
                PluginDebug($"Ingrediant: {ingrediant} exist currently, updating amount");
                AllItems[ingrediant] += amount;
            }
            else if (!AllItems.ContainsKey(ingrediant))
            {
                PluginDebug($"Ingrediant: {ingrediant} does not exist, adding to list");
                AllItems.Add(ingrediant, amount);
            }

            var subRecipe = RecipeSheet.FirstOrDefault(r => r.ItemResult.Value.RowId == ingrediant);
            if (subRecipe.RowId != 0)
            {
                // If the item is a recipe, check the recipe sheet for all ingredients
                CheckItems(ingrediant, runAmount, RecipeSheet);
            }
        }

    }

    #endregion
}

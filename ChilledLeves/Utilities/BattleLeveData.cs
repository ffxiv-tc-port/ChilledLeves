using Lumina.Excel.Sheets;
using System.Collections.Generic;

namespace ChilledLeves.Utilities;

/// <summary>
/// 戰鬥理符（傭兵作業，LeveAssignmentType 1）的唯讀資料，從遊戲資料表建；只供顯示與診斷，不進
/// <see cref="Data.LeveDictionary"/>（進了就能被加進工作清單執行）。只在框架執行緒呼叫。
/// </summary>
public static class BattleLeveData
{
    public const uint BattleAssignmentType = 1;

    public sealed record Row(
        uint LeveId,
        string Name,
        uint Level,
        uint Rule,
        string RuleName,
        string Place,
        uint ClientNpcId,
        string ClientName,
        bool ClientFromSheet,
        uint StartTerritory,
        Vector3 StartCenter,
        float StartRadius,
        int AllowanceCost,
        uint TimeLimit,
        uint[] TargetNameIds,
        string Targets);

    private static List<Row>? rows;
    private static Dictionary<uint, Row>? byId;

    public static IReadOnlyList<Row> Rows => rows ??= Build();

    public static Dictionary<uint, Row> ById
        => byId ??= Rows.ToDictionary(r => r.LeveId);

    public static bool IsBattleLeve(uint leveId) => leveId != 0 && ById.ContainsKey(leveId);

    /// <summary>BattleLeveRule 表只有英文內部名，台服顯示用任務名前綴的官方用語。</summary>
    public static string RuleDisplayName(uint rule) => rule switch
    {
        1 => "討伐",
        2 => "獲得",
        3 => "追擊",
        5 => "懷柔",
        6 => "搜索",
        7 => "索敵",
        8 => "巡邏",
        9 => "引導",
        10 => "焚書",
        11 => "迎擊",
        _ => $"?({rule})",
    };

    private static List<Row> Build()
    {
        var result = new List<Row>();
        var leveSheet = Svc.Data.GetExcelSheet<Leve>();
        var battleSheet = Svc.Data.GetExcelSheet<BattleLeve>();
        var nameSheet = Svc.Data.GetExcelSheet<BNpcName>();
        var failed = 0;
        foreach (var leve in leveSheet)
        {
            if (leve.LeveAssignmentType.RowId != BattleAssignmentType)
                continue;
            var name = leve.Name.ToString().Replace("<nbsp>", " ").Replace("<->", "");
            if (name.Length == 0)
                continue;
            try
            {
                result.Add(BuildRow(leve, name, battleSheet, nameSheet));
            }
            catch (Exception e)
            {
                if (failed++ == 0)
                    Svc.Log.Information($"[ChilledLeves] 戰鬥理符資料：理符 {leve.RowId} 讀表失敗，略過（{e.GetType().Name}: {e.Message}）");
            }
        }
        result.Sort((a, b) => a.Level != b.Level ? a.Level.CompareTo(b.Level) : a.LeveId.CompareTo(b.LeveId));
        Svc.Log.Information($"[ChilledLeves] 戰鬥理符資料：{result.Count} 張（委託人取自遊戲資料 {result.Count(r => r.ClientFromSheet)} 張，讀表失敗 {failed} 張）");
        return result;
    }

    private static Row BuildRow(Leve leve, string name, Lumina.Excel.ExcelSheet<BattleLeve> battleSheet, Lumina.Excel.ExcelSheet<BNpcName> nameSheet)
    {
        uint rule = 0;
        var targetIds = new List<uint>();
        if (battleSheet.TryGetRow(leve.DataId.RowId, out var battle))
        {
            rule = battle.Rule.RowId;
            foreach (var d in battle.LeveData)
            {
                var id = d.BNpcName.RowId;
                if (id != 0 && !targetIds.Contains(id))
                    targetIds.Add(id);
            }
        }
        var targets = string.Join("、", targetIds.Select(id => nameSheet.TryGetRow(id, out var n) ? n.Singular.ToString() : id.ToString()));

        uint clientId = 0;
        var fromSheet = false;
        if (leve.LevelLevemete.ValueNullable is { } meteLevel && meteLevel.Object.RowId != 0)
        {
            clientId = meteLevel.Object.RowId;
            fromSheet = true;
        }
        else
        {
            clientId = LeveVendor.FirstOrDefault(pair => pair.Value.Contains(leve.RowId)).Key;
        }
        var clientName = clientId == 0 ? "?"
            : LeveNPCDict.TryGetValue(clientId, out var vendor) ? vendor.Name
            : Svc.Data.GetExcelSheet<ENpcResident>().TryGetRow(clientId, out var npc) ? npc.Singular.ToString() : clientId.ToString();

        uint territory = 0;
        var center = Vector3.Zero;
        var radius = 0f;
        if (leve.LevelStart.ValueNullable is { } start)
        {
            territory = start.Territory.RowId;
            center = new Vector3(start.X, start.Y, start.Z);
            radius = start.Radius;
        }

        return new Row(
            leve.RowId,
            name,
            leve.ClassJobLevel,
            rule,
            RuleDisplayName(rule),
            leve.PlaceNameStart.ValueNullable?.Name.ToString() ?? "?",
            clientId,
            clientName,
            fromSheet,
            territory,
            center,
            radius,
            leve.AllowanceCost,
            leve.TimeLimit,
            targetIds.ToArray(),
            targets);
    }
}

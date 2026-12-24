using ChilledLeves.Utilities;
using Dalamud.Interface.Utility.Raii;
using System.Collections.Generic;
using TcUiKit;

namespace ChilledLeves.Ui;

/// <summary>戰鬥理符清單（只顯示，不能加入工作清單或執行）與即時診斷面板。</summary>
internal class BattleLeveWindow : Window
{
    private static readonly uint[] RuleOrder = { 1, 2, 3, 11, 6, 8, 10, 7, 5, 9 };
    private int ruleFilter;
    private string nameFilter = "";

    public BattleLeveWindow() : base($"{"Battle Leves (display only)".Loc()} ###ChilledLevesBattleLeves")
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(600, 300),
            MaximumSize = new Vector2(3000, 3000),
        };
        P.windowSystem.AddWindow(this);
    }

    public override void Draw()
    {
        ImGuiEx.EzTabBar("ChilledLevesBattleLeveTabs",
            ("Battle leve list".Loc(), DrawList, null, true),
            ("Live diagnostics".Loc(), DrawDiagnostics, null, true));
    }

    private void DrawList()
    {
        try
        {
            DrawListCore();
        }
        catch (Exception e)
        {
            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), $"{e.GetType().Name}: {e.Message}");
        }
    }

    private void DrawListCore()
    {
        ImGui.TextWrapped("Battle leves are listed for reference only and cannot be added to the worklist or run yet.".Loc());
        TcUi.InfoMarker("While a battle leve is accepted, diagnostics are written to the log (Information) when values change.".Loc());

        var rows = BattleLeveData.Rows;
        ImGui.SetNextItemWidth(TcUi.Px(120));
        var preview = ruleFilter == 0 ? "All types".Loc() : BattleLeveData.RuleDisplayName((uint)ruleFilter);
        using (var combo = ImRaii.Combo("###BattleRuleFilter", preview))
        {
            if (combo)
            {
                if (ImGui.Selectable("All types".Loc(), ruleFilter == 0))
                    ruleFilter = 0;
                foreach (var r in RuleOrder)
                    if (ImGui.Selectable($"{BattleLeveData.RuleDisplayName(r)} ({rows.Count(x => x.Rule == r)})", ruleFilter == r))
                        ruleFilter = (int)r;
            }
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(TcUi.Px(200));
        ImGui.InputTextWithHint("###BattleNameFilter", "Filter:".Loc(), ref nameFilter, 100);

        using var table = ImRaii.Table("###BattleLeveTable", 8,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit);
        if (!table)
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Lv".Loc());
        ImGui.TableSetupColumn("Type".Loc());
        ImGui.TableSetupColumn("Leve Name".Loc(), ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Area".Loc());
        ImGui.TableSetupColumn("Client".Loc());
        ImGui.TableSetupColumn("Targets".Loc());
        ImGui.TableSetupColumn("Cost".Loc());
        ImGui.TableSetupColumn("Accepted".Loc());
        ImGui.TableHeadersRow();

        foreach (var r in rows)
        {
            if (ruleFilter != 0 && r.Rule != ruleFilter)
                continue;
            if (nameFilter.Length > 0 && !r.Name.Contains(nameFilter, StringComparison.OrdinalIgnoreCase)
                && !r.Place.Contains(nameFilter, StringComparison.OrdinalIgnoreCase)
                && !r.ClientName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
                continue;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(r.Level.ToString());
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(r.RuleName);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(r.Name);
            if (TcUi.Hovered())
                TcUi.Tooltip($"LeveID {r.LeveId}\n{"Time limit: ?? min".Loc(r.TimeLimit)}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(r.Place);
            ImGui.TableNextColumn();
            if (r.ClientNpcId == 0)
                ImGui.TextDisabled("?");
            else
                ImGui.TextUnformatted(r.ClientName);
            ImGui.TableNextColumn();
            if (r.TargetNameIds.Length == 0)
                ImGui.TextDisabled("-");
            else
                ImGui.TextUnformatted(r.Targets);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(r.AllowanceCost.ToString());
            ImGui.TableNextColumn();
            if (IsAccepted(r.LeveId))
                ImGui.TextUnformatted("●");
        }
    }

    public static void DrawDiagnostics()
    {
        // 原生欄位對不上時只在面板上顯示錯誤，不讓例外擲出 Draw。
        try
        {
            DrawDiagnosticsCore();
        }
        catch (Exception e)
        {
            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), $"{e.GetType().Name}: {e.Message}");
        }
    }

    private static void DrawDiagnosticsCore()
    {
        ImGui.TextWrapped("Read-only: this panel never targets, acts or moves. Values are re-read every frame.".Loc());

        var slots = BattleLeveDiag.ReadLeveSlots();
        ImGui.Separator();
        ImGui.TextUnformatted("Accepted battle leves".Loc());
        if (slots.Count == 0)
            ImGui.TextDisabled("None".Loc());
        foreach (var s in slots)
        {
            var name = BattleLeveData.ById.TryGetValue(s.LeveId, out var row) ? row.Name : "?";
            ImGui.TextUnformatted($"[{s.Slot}] {s.LeveId} {name}  {s.Signature}");
        }

        ImGui.Separator();
        var director = BattleLeveDiag.ReadDirector(out var directorAddress);
        if (director == null)
        {
            ImGui.TextDisabled("BattleLeveDirector: not present".Loc());
        }
        else
        {
            ImGui.TextUnformatted($"BattleLeveDirector: eventId=0x{director.EventId:X8} leve={director.LeveId} rule={director.Rule}({BattleLeveData.RuleDisplayName((uint)director.Rule)}) variant={director.Variant} seq={director.Sequence}");
            ImGui.TextUnformatted($"recLv={director.RecommendedLevel} maxDiff={director.MaxDifficulty} jobLv={director.ClassJobLevel} eventItem={director.EventItemId} start={director.StartTs} end={director.EndTs}");
            ImGui.TextWrapped($"todoSeq=[{director.ToDoSequence}] objectives=[{director.ObjectiveIds}]");
            ImGui.TextWrapped($"leveData=[{director.LeveData}]");
            ImGui.TextWrapped($"inToDo={director.ShownInToDo} 「{director.ToDoTitle}」「{director.ToDoObjective}」");
            if (director.OtherDirectors.Length > 0)
                ImGui.TextDisabled($"others=[{director.OtherDirectors}]");
        }

        ImGui.Separator();
        var mobs = BattleLeveDiag.ReadNearbyMobs(director, directorAddress, slots);
        ImGui.TextUnformatted("Nearby battle NPCs (within ?? yalms): ??".Loc(BattleLeveDiag.MobRange.ToString("0"), mobs.Count));
        DrawMobTable(mobs);
    }

    private static void DrawMobTable(List<BattleLeveDiag.MobSnap> mobs)
    {
        using var table = ImRaii.Table("###BattleLeveMobs", 14,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY | ImGuiTableFlags.ScrollX | ImGuiTableFlags.SizingFixedFit);
        if (!table)
            return;
        ImGui.TableSetupScrollFreeze(1, 1);
        foreach (var h in new[] { "Name", "Dist", "BaseId", "NameId", "Icon", "DataIcon", "Kind", "Owner", "EventId", "Director", "LeveName", "Combat", "Tagger", "Target" })
            ImGui.TableSetupColumn(h);
        ImGui.TableHeadersRow();
        foreach (var m in mobs)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(m.Name);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(m.Distance.ToString("0.0"));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(m.BaseId.ToString());
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(m.NameId.ToString());
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(m.NamePlateIconId.ToString());
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(m.DataIcon.ToString());
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{m.Kind}/{m.SubKind}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"0x{m.OwnerId:X8}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"0x{m.EventId:X8}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(m.HandlerIsDirector ? "Y" : "-");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(m.NameInLeve ? "Y" : "-");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(m.InCombat ? "Y" : "-");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{m.TagType}:{m.Tagger}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(m.Target);
        }
    }
}

using ChilledLeves.Scheduler;
using ChilledLeves.Utilities;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Style;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ChilledLeves.Ui;

internal class GatherModeUi : Window
{
    public GatherModeUi() :
        base($"{"Priority Leve Grind Window".Loc()} {P.GetType().Assembly.GetName().Version} ###GatherModeWorkshopWindow")
    {
        Flags = ImGuiWindowFlags.None;
        P.windowSystem.AddWindow(this);
        AllowPinning = false;
    }

    public void Dispose() { }

    public override void PreDraw()
    {
        base.PreDraw();
        // Window 套用 SizeConstraints 時會再乘 GlobalScale，這裡先除掉，只留字級比。
        SizeConstraints = new()
        {
            MinimumSize = new Vector2(400, 400).Scale() / ImGuiHelpers.GlobalScale,
            MaximumSize = new Vector2(2000, 2000).Scale() / ImGuiHelpers.GlobalScale,
        };
    }

    public override void Draw()
    {
        // Check for Ice theme
        bool usingIceTheme = C.UseIceTheme;
        
        // Reset style tracking at the start of each frame when debugging
        if (usingIceTheme)
        {
            ThemeHelper.ResetStyleTracking();
        }
        
        // Use try/finally to guarantee style cleanup
        int styleCount = 0;
        try
        {
            // Begin theming
            styleCount = ThemeHelper.BeginTheming(usingIceTheme);
            
            // Draw all UI content
            GatheringMode();
        }
        finally
        {
            // Always clean up styles, even if exceptions occur
            ThemeHelper.EndTheming(usingIceTheme, styleCount);
        }
    }

    #region Gathering Specific Planner

    // 第一次畫的時候才組：LeveDictionary 由 MainWindow 建構子填，型別初始化時不保證已填。
    private static List<uint>? npcIds;
    private static List<uint> NpcIds => npcIds is { Count: > 0 } ? npcIds : npcIds = LeveDictionary.Values
        .Select(x => x.LeveVendorID)
        .Distinct()
        .ToList();

    /// <summary>採集模式實際支援的理符類型：PopulateDictionary 只收 CraftFisherJobs（4～12），採掘師（2）、園藝師（3）的理符不在字典裡。</summary>
    private static readonly uint[] SupportedGatherClassTypes = [4];
    private static bool IsSupportedGatherClass(uint classType) => SupportedGatherClassTypes.Contains(classType);
    private static string ClassTypeLabel(uint classType) => LeveTypeDict.TryGetValue(classType, out var t) ? t.LeveClassType : classType.ToString();
    private static List<string> RunUntilList = new List<string>() { "Lv.", "All Leves Complete", "Just Because" };

    private static void CenterTextV2(string text)
    {
        float columnWidth = ImGui.GetColumnWidth();
        float textWidth = ImGui.CalcTextSize(text).X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (columnWidth - textWidth) * 0.5f);
        ImGui.Text(text);
    }

    private static void GatheringMode()
    {
        // Get font scaling metrics
        float textLineHeight = ImGui.GetTextLineHeight();
        float fontScale = ImGui.GetIO().FontGlobalScale;
        float scaledSpacing = ImGui.GetStyle().ItemSpacing.Y * fontScale;
        
        // Get theme setting (but don't set window styles - Draw method handles that)
        bool usingIceTheme = C.UseIceTheme;
        
        RefreshSelectedLeves();
        
        // Navigation buttons section with StyleScope for guaranteed cleanup
        if (usingIceTheme)
        {
            using var navStyle = new ThemeHelper.StyleScope();
            
            // Apply button styling
            navStyle.PushColor(ImGuiCol.Button, ThemeHelper.ButtonBg)
                   .PushColor(ImGuiCol.ButtonHovered, ThemeHelper.ButtonHovered)
                   .PushColor(ImGuiCol.ButtonActive, ThemeHelper.ButtonActive)
                   .PushVar(ImGuiStyleVar.FrameRounding, 4.0f);
            
            float navButtonHeight = textLineHeight * 1.5f;
            float btnPadding = 8f.Scale();
            float mainBtnWidth = ImGui.CalcTextSize("Main Window".Loc()).X + btnPadding * 2;
            float worklistBtnWidth = ImGui.CalcTextSize("Worklist Window".Loc()).X + btnPadding * 2;
            
            // Left-aligned buttons
            ImGui.BeginGroup();
            if (ImGui.Button("Main Window".Loc(), new Vector2(mainBtnWidth, navButtonHeight)))
            {
                P.mainWindow.IsOpen = true;
            }
            
            ImGui.SameLine();
            
            if (ImGui.Button("Worklist Window".Loc(), new Vector2(worklistBtnWidth, navButtonHeight)))
            {
                P.workListUi.IsOpen = true;
            }
            ImGui.EndGroup();
            
            // Right-aligned allowances info
            float windowWidth = ImGui.GetWindowWidth() - 20; // To give a little bit of room for the text in case of scroll bar
            string allowancesInfo = "Allowances: ??/100 | Next in: ??".Loc(Allowances, NextAllowances.ToString("hh':'mm':'ss"));
            float infoWidth = ImGui.CalcTextSize(allowancesInfo).X;
            
            ImGui.SameLine(windowWidth - infoWidth - btnPadding);
            
            // Add ice theme styling for the text
            using var textStyle = new ThemeHelper.StyleScope();
            textStyle.PushColor(ImGuiCol.Text, ThemeHelper.IceBlue);
            ImGui.Text(allowancesInfo);
        }
        else
        {
            float navButtonHeight = textLineHeight * 1.5f;
            float btnPadding = 8f.Scale();
            float mainBtnWidth = ImGui.CalcTextSize("Main Window".Loc()).X + btnPadding * 2;
            float worklistBtnWidth = ImGui.CalcTextSize("Worklist Window".Loc()).X + btnPadding * 2;
            
            // Left-aligned buttons
            ImGui.BeginGroup();
            if (ImGui.Button("Main Window".Loc(), new Vector2(mainBtnWidth, navButtonHeight)))
            {
                P.mainWindow.IsOpen = true;
            }
            
            ImGui.SameLine();
            
            if (ImGui.Button("Worklist Window".Loc(), new Vector2(worklistBtnWidth, navButtonHeight)))
            {
                P.workListUi.IsOpen = true;
            }
            ImGui.EndGroup();
            
            // Right-aligned allowances info
            float windowWidth = ImGui.GetWindowWidth();
            string allowancesInfo = "Allowances: ??/100 | Next in: ??".Loc(Allowances, NextAllowances.ToString("hh':'mm':'ss"));
            float infoWidth = ImGui.CalcTextSize(allowancesInfo).X;
            
            ImGui.SameLine(windowWidth - infoWidth - btnPadding);
            ImGui.Text(allowancesInfo);
        }
        
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        
        // Main settings table with StyleScope for complete style isolation
        if (usingIceTheme)
        {
            using var tableStyles = new ThemeHelper.StyleScope();
            
            // Apply comprehensive styling using StyleScope instead of individual pushes
            tableStyles.PushColor(ImGuiCol.ChildBg, ThemeHelper.ChildBg)
                      .PushColor(ImGuiCol.TableHeaderBg, ThemeHelper.DeepIceBlue)
                      .PushColor(ImGuiCol.Header, ThemeHelper.HeaderBg)
                      .PushColor(ImGuiCol.HeaderHovered, ThemeHelper.HeaderHovered)
                      .PushColor(ImGuiCol.HeaderActive, ThemeHelper.HeaderActive);
                
            if (ImGui.BeginTable("Gathering Leve Settings", 2, ImGuiTableFlags.Borders))
            {
                // Use dynamic column width based on font size
                float tableColumn1Width = Math.Max(150, textLineHeight * 10);
                float tableColumn2Width = Math.Max(500, textLineHeight * 30);

                ImGui.TableSetupColumn("Text Information".Loc() + "###GatheringSettingsLabel", ImGuiTableColumnFlags.WidthFixed, tableColumn1Width);
                ImGui.TableSetupColumn("Setting Selection".Loc() + "###GatheringSettingsValue", ImGuiTableColumnFlags.WidthFixed, tableColumn2Width);
                
                ImGui.TableHeadersRow();
        
                // Now continue with the table content
                DrawGatheringTableRows(textLineHeight, fontScale, usingIceTheme);
                
                ImGui.EndTable();
            }
            // No need for cleanup with StyleScope - it's handled by the using statement
        }
        else
        {
            if (ImGui.BeginTable("Gathering Leve Settings", 2, ImGuiTableFlags.Borders))
            {
                // Use dynamic column width based on font size
                float tableColumn1Width = Math.Max(150, textLineHeight * 10);
                float tableColumn2Width = Math.Max(500, textLineHeight * 30);

                ImGui.TableSetupColumn("Text Information".Loc() + "###GatheringSettingsLabel", ImGuiTableColumnFlags.WidthFixed, tableColumn1Width);
                ImGui.TableSetupColumn("Setting Selection".Loc() + "###GatheringSettingsValue", ImGuiTableColumnFlags.WidthFixed, tableColumn2Width);
                
                ImGui.TableHeadersRow();
                
                // Table content
                DrawGatheringTableRows(textLineHeight, fontScale, usingIceTheme);
                
                ImGui.EndTable();
            }
        }
        
        // Add spacing
        ImGui.Spacing();
        ImGui.Spacing();
        
        // Action Buttons with StyleScope for guaranteed cleanup
        if (usingIceTheme)
        {
            using var btnStyle = new ThemeHelper.StyleScope();
            
            btnStyle.PushColor(ImGuiCol.Button, ThemeHelper.ButtonBg)
                   .PushColor(ImGuiCol.ButtonHovered, ThemeHelper.ButtonHovered)
                   .PushColor(ImGuiCol.ButtonActive, ThemeHelper.ButtonActive)
                   .PushVar(ImGuiStyleVar.FrameRounding, 4.0f);
            
            float buttonHeight = textLineHeight * 1.5f;
            DrawGatheringButtons(buttonHeight);
        }
        else
        {
            float buttonHeight = textLineHeight * 1.5f;
            DrawGatheringButtons(buttonHeight);
        }

        // Draw the Crafting Workshop table with StyleScope for proper cleanup
        ImGui.Dummy(new Vector2(0, 7));
        
        // Draw detailed leve table - completely isolated with StyleScope
        using (var scope = new ThemeHelper.StyleScope())
        {
            ImGui.PushID("CraftingWorkshopTableScope");
            
            if (usingIceTheme)
            {
                // Apply styles for themed table using StyleScope
                scope.PushColor(ImGuiCol.ChildBg, ThemeHelper.ChildBg)
                     .PushColor(ImGuiCol.TableHeaderBg, ThemeHelper.DeepIceBlue)
                     .PushColor(ImGuiCol.Header, ThemeHelper.HeaderBg)
                     .PushColor(ImGuiCol.HeaderHovered, ThemeHelper.HeaderHovered)
                     .PushColor(ImGuiCol.HeaderActive, ThemeHelper.HeaderActive);
                
                if (ImGui.BeginTable($"Crafting Workshop List", 8, ImGuiTableFlags.RowBg | ImGuiTableFlags.Reorderable | ImGuiTableFlags.Borders | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit))
                {
                    // Columns for the crafters
                    ImGui.TableSetupColumn("Prio".Loc() + "###GatheringLevePrio", ImGuiTableColumnFlags.WidthFixed, 50f.Scale());
                    ImGui.TableSetupColumn("Complete?".Loc() + "###GatheringLeveComplete", ImGuiTableColumnFlags.WidthFixed, 100f.Scale());
                    ImGui.TableSetupColumn("Level".Loc() + "###GatheringLeveLevel", ImGuiTableColumnFlags.WidthFixed, 50f.Scale());
                    ImGui.TableSetupColumn("Leve Name".Loc() + "###GatheringLeveName", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Item Turnin".Loc() + "###GatheringTurninItems", ImGuiTableColumnFlags.WidthFixed, 100f.Scale());
                    ImGui.TableSetupColumn("Need".Loc() + "###GatheringAmountNecessary", ImGuiTableColumnFlags.WidthFixed, 50f.Scale());
                    ImGui.TableSetupColumn("Have".Loc() + "###GatheringCompleteCheck", ImGuiTableColumnFlags.WidthFixed, 100f.Scale());
                    ImGui.TableSetupColumn("Triple?".Loc() + "###GatheringTripleTurnin");
                    
                    ImGui.TableHeadersRow();
                    
                    DrawGatheringTableContent();
                    
                    ImGui.EndTable();
                }
            }
            else
            {
                if (ImGui.BeginTable($"Crafting Workshop List", 8, ImGuiTableFlags.RowBg | ImGuiTableFlags.Reorderable | ImGuiTableFlags.Borders | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit))
                {
                    // Columns for the crafters
                    ImGui.TableSetupColumn("Prio".Loc() + "###GatheringLevePrio", ImGuiTableColumnFlags.WidthFixed, 50f.Scale());
                    ImGui.TableSetupColumn("Complete?".Loc() + "###GatheringLeveComplete", ImGuiTableColumnFlags.WidthFixed, 100f.Scale());
                    ImGui.TableSetupColumn("Level".Loc() + "###GatheringLeveLevel", ImGuiTableColumnFlags.WidthFixed, 50f.Scale());
                    ImGui.TableSetupColumn("Leve Name".Loc() + "###GatheringLeveName", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Item Turnin".Loc() + "###GatheringTurninItems", ImGuiTableColumnFlags.WidthFixed, 100f.Scale());
                    ImGui.TableSetupColumn("Need".Loc() + "###GatheringAmountNecessary", ImGuiTableColumnFlags.WidthFixed, 50f.Scale());
                    ImGui.TableSetupColumn("Have".Loc() + "###GatheringCompleteCheck", ImGuiTableColumnFlags.WidthFixed, 100f.Scale());
                    ImGui.TableSetupColumn("Triple?".Loc() + "###GatheringTripleTurnin");
                    
                    ImGui.TableHeadersRow();
                    
                    DrawGatheringTableContent();
                    
                    ImGui.EndTable();
                }
            }
            
            ImGui.PopID();
        }
    }

    // Extract table content drawing to separate method for better organization
    private static void DrawGatheringTableContent()
    {
        // SelectedLeves 就是下面「委託人＋類型」篩選的結果、順序同字典：不必每幀走完整個字典。
        foreach (var selectedId in SelectedLeves)
        {
            if (!LeveDictionary.TryGetValue(selectedId, out var selectedData))
                continue;
            var kdp = new KeyValuePair<uint, LeveDataDict>(selectedId, selectedData);
            var leveID = kdp.Key;
            var leveLevel = kdp.Value.Level;
            var leveName = kdp.Value.LeveName;
            var leveVendorId = kdp.Value.LeveVendorID;
            var leveVendorName = kdp.Value.LeveVendorName;
            var jobAssignment = kdp.Value.JobAssignmentType;
            var zoneId = LeveNPCDict[leveVendorId].ZoneID;
            var priority = kdp.Value.Priority;
            
            if (leveVendorId != C.SelectedNpcId || jobAssignment != C.ClassJobType)
            {
                continue;
            }
            
            ImGui.TableNextRow();
            
            ImGui.PushID((int)leveID);
            ImGui.TableSetColumnIndex(0);
            if (ImGui.DragInt("###GatheringPriority", ref priority))
            {
                kdp.Value.Priority = priority;
                if (!C.LevePriority.ContainsKey(leveID))
                {
                    C.LevePriority.Add(leveID, priority);
                }
                else if (C.LevePriority.ContainsKey(leveID))
                {
                    C.LevePriority[leveID] = priority;
                }
                C.Save();
            }
            
            ImGui.TableNextColumn();
            bool leveCompleted = IsComplete(leveID);

            uint statusIndex = (uint)(leveCompleted ? 1 : 2);

            // Default occurs on texture loading returning null, checks if non-null
            var wrap = LeveStatusDict[statusIndex].GetWrapOrDefault();
            if (wrap != null)
                ImGui.Image(wrap.Handle, new Vector2(20, 20));

            ImGui.TableNextColumn();
            CenterTextV2($"{leveLevel}");
            
            ImGui.TableNextColumn();
            ImGui.Text($"{leveName}");

            if (CraftFisherJobs.Contains(jobAssignment))
            {
                var ItemImage = CraftDictionary[leveID].ItemIcon.GetWrapOrEmpty();
                var itemName = CraftDictionary[leveID].ItemName;
                var itemNeed = CraftDictionary[leveID].TurninAmount;
                var itemId = CraftDictionary[leveID].ItemID;

                ImGui.TableNextColumn();
                ImGui.Image(ItemImage.Handle, new Vector2(20, 20));
                ImGui.SameLine(0, 5);
                ImGui.Text($"{itemName}");

                ImGui.TableNextColumn();
                CenterTextV2($"{itemNeed}");

                ImGui.TableNextColumn();
                var itemHave = GetItemCount((int)CraftDictionary[leveID].ItemID);
                CenterTextV2($"{itemHave}");

                ImGui.TableNextColumn();
                bool tripleTurnin = CraftDictionary[leveID].RepeatAmount > 1;
                FancyCheckmark(tripleTurnin);
            }
            
            ImGui.PopID();
        }
    }

    private static void DrawGatheringButtons(float buttonHeight)
    {
        // Drawing start button
        using (ImRaii.Disabled(SchedulerMain.AreWeTicking || !IsSupportedGatherClass(C.ClassJobType)))
        {
            if (ImGui.Button("Start Gathering Leves".Loc(), new Vector2(ImGui.GetContentRegionAvail().X, buttonHeight)))
            {
                SchedulerMain.WorkListMode = false;
                SchedulerMain.GatheringMode = true;
                SchedulerMain.EnablePlugin();
            }
        }
        
        // Drawing stop button
        using (ImRaii.Disabled(!SchedulerMain.AreWeTicking))
        {
            if (ImGui.Button("Stop Gathering Leves".Loc(), new Vector2(ImGui.GetContentRegionAvail().X, buttonHeight)))
            {
                SchedulerMain.StopByUser();
            }
        }
    }

    private static void DrawGatheringTableRows(float textLineHeight, float fontScale, bool usingIceTheme)
    {

        // Row 1 - NPC Selection
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);
        ImGui.Text("Levequest NPC:".Loc());

        ImGui.TableNextColumn();
        string selectableText = $"{C.SelectedNpcName} → {C.LocationName}";
        
        // Use a themed text color for the NPC selection
        if (usingIceTheme)
        {
            using var textStyle = new ThemeHelper.StyleScope();
            textStyle.PushColor(ImGuiCol.Text, ThemeHelper.FrostWhite);

            using (ImRaii.Disabled(SchedulerMain.AreWeTicking))
            {
                if (ImGui.Button("Open NPC Selection".Loc()))
                    ImGui.OpenPopup("NPC Selection Popup"); // Open the popup when the selectable is clicked
            }
            ImGui.SameLine();
            ImGui.Text(selectableText);
        }
        else
        {
            using (ImRaii.Disabled(SchedulerMain.AreWeTicking))
            {
                if (ImGui.Button("Open NPC Selection".Loc()))
                    ImGui.OpenPopup("NPC Selection Popup"); // Open the popup when the selectable is clicked
            }

            ImGui.SameLine();
            ImGui.Text(selectableText);
        }

        // NPC Selection Popup - NO ID SCOPE to avoid breaking popup behavior
        if (ImGui.BeginPopup("NPC Selection Popup"))
        {
            // 執行中換委託人＝排程下一輪換一組理符：彈窗照開，但選不了。
            using (ImRaii.Disabled(SchedulerMain.AreWeTicking))
            {
                // Create a table inside the popup
                if (usingIceTheme)
                {
                    // Use StyleScope for guaranteed cleanup of styles
                    using (var tableStyles = new ThemeHelper.StyleScope())
                    {
                        // Add styling for the table with proper cleanup
                        tableStyles.PushColor(ImGuiCol.TableHeaderBg, ThemeHelper.DeepIceBlue)
                                  .PushColor(ImGuiCol.Header, ThemeHelper.HeaderBg)
                                  .PushColor(ImGuiCol.HeaderHovered, ThemeHelper.HeaderHovered)
                                  .PushColor(ImGuiCol.HeaderActive, ThemeHelper.HeaderActive);
                    
                        if (ImGui.BeginTable("NPC Table", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
                        {
                            // Define column widths
                            ImGui.TableSetupColumn("NPC Name".Loc() + "###NpcPickerName", ImGuiTableColumnFlags.WidthFixed, 200f.Scale());
                            ImGui.TableSetupColumn("Level".Loc() + "###NpcPickerLevel", ImGuiTableColumnFlags.WidthFixed, 50f.Scale());
                            ImGui.TableSetupColumn("Location".Loc() + "###NpcPickerLocation", ImGuiTableColumnFlags.WidthFixed, 200f.Scale());
                            ImGui.TableHeadersRow();
                        
                            // Loop through each NPC ID and display their name and location in the table
                            foreach (var npcId in NpcIds)
                            {
                                string npcName = NPCName(npcId); // Get NPC name
                                string npcLocation = ZoneName(LeveNPCDict[npcId].ZoneID); // Get NPC location
        
                                // Create the row
                                ImGui.TableNextRow();
                                ImGui.TableSetColumnIndex(0);
                            
                                // Highlight the selected NPC with the ice theme
                                bool isSelected = npcId == C.SelectedNpcId;
                                if (isSelected)
                                {
                                    using (var rowStyle = new ThemeHelper.StyleScope())
                                    {
                                        rowStyle.PushColor(ImGuiCol.Header, ThemeHelper.HeaderBg)
                                               .PushColor(ImGuiCol.HeaderHovered, ThemeHelper.HeaderHovered)
                                               .PushColor(ImGuiCol.HeaderActive, ThemeHelper.HeaderActive);
                                           
                                        if (ImGui.Selectable(npcName, true))
                                        {
                                            C.SelectedNpcId = npcId; // Update selected NPC ID
                                            C.SelectedNpcName = npcName; // Update selected NPC Name
                                            C.LocationName = npcLocation;
                                            C.Save();
                                            ImGui.CloseCurrentPopup(); // Close the popup after selection
                                        }
                                    }
                                }
                                else
                                {
                                    if (ImGui.Selectable(npcName, false))
                                    {
                                        C.SelectedNpcId = npcId; // Update selected NPC ID
                                        C.SelectedNpcName = npcName; // Update selected NPC Name
                                        C.LocationName = npcLocation;
                                        C.Save();
                                        ImGui.CloseCurrentPopup(); // Close the popup after selection
                                    }
                                }

                                ImGui.TableSetColumnIndex(1);
                                string leveLevels = "";
                                if (C.ClassJobType == 4)
                                {
                                    leveLevels = LeveNPCDict[npcId].FshLeveLevels;
                                }
                                else if (C.ClassJobType == 3)
                                {
                                    leveLevels = LeveNPCDict[npcId].BtnLeveLevels;
                                }
                                else if (C.ClassJobType == 2)
                                {
                                    leveLevels = LeveNPCDict[npcId].MinLeveLevels;
                                }
                                CenterTextV2(leveLevels);
        
                                ImGui.TableSetColumnIndex(2);
                                ImGui.Text(npcLocation); // Display NPC location in the second column
                            }
        
                            ImGui.EndTable(); // End the table
                        }
                    } // StyleScope automatically cleans up all styles when disposed
                }
                else
                {
                    // Non-themed table
                    if (ImGui.BeginTable("NPC Table", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
                    {
                        // Define column widths
                        ImGui.TableSetupColumn("NPC Name".Loc() + "###NpcPickerName", ImGuiTableColumnFlags.WidthFixed, 200f.Scale());
                        ImGui.TableSetupColumn("Level".Loc() + "###NpcPickerLevel", ImGuiTableColumnFlags.WidthFixed, 50f.Scale());
                        ImGui.TableSetupColumn("Location".Loc() + "###NpcPickerLocation", ImGuiTableColumnFlags.WidthFixed, 200f.Scale());
                        ImGui.TableHeadersRow();
    
                        // Loop through each NPC ID and display their name and location in the table
                        foreach (var npcId in NpcIds)
                        {
                            string npcName = NPCName(npcId); // Get NPC name
                            string npcLocation = ZoneName(LeveNPCDict[npcId].ZoneID); // Get NPC location
    
                            // Create the row
                            ImGui.TableNextRow();
                            ImGui.TableSetColumnIndex(0);
                            if (ImGui.Selectable(npcName, npcId == C.SelectedNpcId)) // Check if it's the selected item
                            {
                                C.SelectedNpcId = npcId; // Update selected NPC ID
                                C.SelectedNpcName = npcName; // Update selected NPC Name
                                C.LocationName = npcLocation;
                                C.Save();
                                ImGui.CloseCurrentPopup(); // Close the popup after selection
                            }

                            ImGui.TableSetColumnIndex(1);
                            string leveLevels = "";
                            if (C.ClassJobType == 4)
                            {
                                leveLevels = LeveNPCDict[npcId].FshLeveLevels;
                            }
                            else if (C.ClassJobType == 3)
                            {
                                leveLevels = LeveNPCDict[npcId].BtnLeveLevels;
                            }
                            else if (C.ClassJobType == 2)
                            {
                                leveLevels = LeveNPCDict[npcId].MinLeveLevels;
                            }
                            CenterTextV2(leveLevels);

                            ImGui.TableSetColumnIndex(2);
                            ImGui.Text(npcLocation); // Display NPC location in the second column
                        }
    
                        ImGui.EndTable(); // End the table
                    }
                }
            }

            ImGui.EndPopup(); // End the popup
        }
        
        // Row 2 - Class Selection
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);
        ImGui.Text("Class".Loc());

        ImGui.TableNextColumn();
        float classComboWidth = Math.Max(120, textLineHeight * 7);
        ImGui.SetNextItemWidth(classComboWidth);

        // 顯示一律由 ClassJobType 反推：存起來的 ClassSelected（預設 "Fisher"）不是遊戲表名稱，會被誤顯示成清單第一項。
        ImGui.PushID("ClassComboScope");
        try
        {
            using var comboStyles = new ThemeHelper.StyleScope();
            if (usingIceTheme)
            {
                comboStyles.PushColor(ImGuiCol.FrameBg, ThemeHelper.FrameBg)
                           .PushColor(ImGuiCol.FrameBgHovered, ThemeHelper.FrameBgHovered)
                           .PushColor(ImGuiCol.FrameBgActive, ThemeHelper.FrameBgActive)
                           .PushColor(ImGuiCol.CheckMark, ThemeHelper.IceBlue);
            }

            // 執行中改職業＝排程下一輪換一組理符，與開始鈕一樣在執行中停用。
            using (ImRaii.Disabled(SchedulerMain.AreWeTicking))
            {
                if (ImGui.BeginCombo("###Class Selection", ClassTypeLabel(C.ClassJobType)))
                {
                    foreach (var classType in SupportedGatherClassTypes)
                    {
                        bool isSelected = classType == C.ClassJobType;

                        ImGui.PushID((int)classType);

                        if (ImGui.Selectable("###hidden", isSelected, ImGuiSelectableFlags.SpanAllColumns))
                        {
                            C.ClassSelected = ClassTypeLabel(classType);
                            C.ClassJobType = classType;
                            C.Save();
                        }

                        ImGui.SameLine();

                        // Scale icon size based on font size
                        float iconSize = Math.Max(20, textLineHeight * 1.2f);
                        if (LeveTypeDict.TryGetValue(classType, out var classIcon))
                            ImGui.Image(classIcon.AssignmentIcon.GetWrapOrEmpty().Handle, new Vector2(iconSize, iconSize));

                        ImGui.SameLine();
                        ImGui.TextUnformatted(ClassTypeLabel(classType));

                        if (isSelected)
                            ImGui.SetItemDefaultFocus();

                        ImGui.PopID();
                    }
                    ImGui.EndCombo();
                }
            }
        }
        finally
        {
            ImGui.PopID();
        }
        
        ImGui.SameLine();
        // Scale icon size based on font size
        float classIconSize = Math.Max(20, textLineHeight * 1.2f);
        if (LeveTypeDict.TryGetValue(C.ClassJobType, out var selectedClassIcon))
            ImGui.Image(selectedClassIcon.AssignmentIcon.GetWrapOrEmpty().Handle, new Vector2(classIconSize, classIconSize));
        if (!IsSupportedGatherClass(C.ClassJobType))
        {
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.DalamudRed, "Not supported yet, pick another class".Loc());
        }

        // Row 3 - Run Until option
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);
        ImGui.Text("Run Until:".Loc());

        ImGui.TableNextColumn();
        float runUntilComboWidth = 0f;
        foreach (string runUntil in RunUntilList)
        {
            float textWidth = ImGui.CalcTextSize(runUntil).X;
            if (textWidth > runUntilComboWidth)
            {
                runUntilComboWidth = textWidth;
            }
        }

        runUntilComboWidth = Math.Max(runUntilComboWidth + 35, textLineHeight * 8);
        ImGui.SetNextItemWidth(runUntilComboWidth);
        
        // Apply control styling for the combo box with proper ID scope
        ImGui.PushID("RunUntilComboScope");
        try
        {
            if (usingIceTheme)
            {
                // Use StyleScope for safer style management
                using (var comboStyles = new ThemeHelper.StyleScope())
                {
                    comboStyles.PushColor(ImGuiCol.FrameBg, ThemeHelper.FrameBg)
                               .PushColor(ImGuiCol.FrameBgHovered, ThemeHelper.FrameBgHovered)
                               .PushColor(ImGuiCol.FrameBgActive, ThemeHelper.FrameBgActive)
                               .PushColor(ImGuiCol.CheckMark, ThemeHelper.IceBlue);
                    
                    if (ImGui.BeginCombo("###Run Until Combo", C.RunUntilSelected.Loc()))
                    {
                        foreach (var selected in RunUntilList)
                        {
                            bool isSelected = (C.RunUntilSelected == selected);
                            if (ImGui.Selectable(selected.Loc() + "###RunUntil" + selected, isSelected))
                            {
                                C.RunUntilSelected = selected;
                                C.Save();
                            }
                            if (isSelected)
                                ImGui.SetItemDefaultFocus();
                        }
                        ImGui.EndCombo();
                    }
                } // StyleScope automatically disposes and cleans up styles
            }
            else
            {
                if (ImGui.BeginCombo("###Run Until Combo", C.RunUntilSelected.Loc()))
                {
                    foreach (var selected in RunUntilList)
                    {
                        bool isSelected = (C.RunUntilSelected == selected);
                        if (ImGui.Selectable(selected.Loc() + "###RunUntil" + selected, isSelected))
                        {
                            C.RunUntilSelected = selected;
                            C.Save();
                        }
                        if (isSelected)
                            ImGui.SetItemDefaultFocus();
                    }
                    ImGui.EndCombo();
                }
            }
        }
        finally
        {
            ImGui.PopID();
        }
        
        if (C.RunUntilSelected == RunUntilList[0])
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(100f.Scale());
            if (ImGui.SliderInt("###Lv Slider", ref C.LevelSliderInput, 1, 100))
            {
                if (C.LevelSliderInput > 100)
                    C.LevelSliderInput = 100;
                else if (C.LevelSliderInput < 1)
                    C.LevelSliderInput = 1;
                C.Save();
            }
        }
    }

    #endregion
}

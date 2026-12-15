using ChilledLeves.Scheduler;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Utility;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace ChilledLeves.Ui
{
    // Class to represent a saved worklist for export/import
    public class SavedWorklist
    {
        public string Name { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public List<LeveEntry> Entries { get; set; } = new List<LeveEntry>();
    }

    internal class WorkListUi : Window
    {
        #region .json stuff (Ice don't touch this)

        // Fields for the WorkListUi class
        private string _worklistSearchFilter = "";

        // Flag to focus the search input when set to true
        private bool _shouldFocusSearch = false;

        // Directory where worklists will be saved
        private static readonly string WorklistDirectory = Path.Combine(Svc.PluginInterface.GetPluginConfigDirectory(), "worklists");
        
        // List of available saved worklists
        private List<SavedWorklist> savedWorklists = new List<SavedWorklist>();
        
        // Input field for naming the worklist to export
        private string exportWorklistName = "";
        
        // Whether the import/export section is expanded
        private bool showImportExport = false;
        
        // Selected worklist index for import
        private int selectedWorklistIndex = -1;
        
        // Import confirmation modal state
        private bool _importConfirmationOpen = false;
        
        // Temporary variable to store the worklist to be imported
        private SavedWorklist _worklistToImport;

        // Flag to indicate if we're creating a new list or editing an imported one
        private bool _isNewList = true;

        // Track the currently loaded worklist file (for save functionality)
        private string _currentWorklistFile = string.Empty;

        // Clipboard import confirmation state
        private bool _clipboardImportConfirmationOpen = false;

        // Temporary clipboard imported worklist
        private SavedWorklist _clipboardWorklist = null;

        #endregion

        public WorkListUi() : 
            base($"{"Worklist".Loc()} [ChilledLeves] {P.GetType().Assembly.GetName().Version} ###WorkListChilledLeves")
        {
            Flags = ImGuiWindowFlags.None;
            P.windowSystem.AddWindow(this);
            AllowPinning = false;
            
            // Create the worklist directory if it doesn't exist
            if (!Directory.Exists(WorklistDirectory))
                Directory.CreateDirectory(WorklistDirectory);
                
            // Load saved worklists on initialization
            LoadSavedWorklists();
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
            
            // Begin theming with improved style boundary
            int styleCount = ThemeHelper.BeginTheming(usingIceTheme);
            
            // Call WorklistMode to render the UI
            WorklistMode(this);
            
            // End theming with proper style restoration
            ThemeHelper.EndTheming(usingIceTheme, styleCount);
        }

        #region JSON Operations

        // Load all saved worklists from the worklists directory
        private void LoadSavedWorklists()
        {
            savedWorklists.Clear();

            if (!Directory.Exists(WorklistDirectory))
            {
                Directory.CreateDirectory(WorklistDirectory);
                return;
            }

            var files = Directory.GetFiles(WorklistDirectory, "*.json");

            foreach (var file in files)
            {
                try
                {
                    var worklist = ParseWorklist(File.ReadAllText(file));
                    if (worklist != null)
                    {
                        savedWorklists.Add(worklist);
                    }
                }
                catch (Exception ex)
                {
                    // Handle deserialization errors
                    Svc.Log.Error($"Error loading worklist: {ex.Message}");
                }
            }

            // Sort worklists by creation date (newest first)
            savedWorklists = savedWorklists.OrderByDescending(w => w.CreatedAt).ToList();
        }

        /// <summary>存檔與剪貼簿共用的讀入點：回傳的清單名稱與項目都不是 null、項目整理過。不是工作清單就回 null，格式壞掉照擲。</summary>
        private static SavedWorklist? ParseWorklist(string json)
        {
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            };
            var worklist = JsonSerializer.Deserialize<SavedWorklist>(json, options);
            if (worklist?.Entries == null)
                return null;

            worklist.Name ??= string.Empty;
            worklist.Entries = LeveEntry.Sanitize(worklist.Entries);
            return worklist;
        }

        // Export the current worklist to a JSON file
        private void ExportWorklist(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;

            if (C.workList.Count == 0)
                return;

            var worklist = new SavedWorklist
            {
                Name = name,
                CreatedAt = DateTime.Now,
                Entries = C.workList.ToList() // Create a copy of the current worklist
            };

            try
            {
                // Serialize worklist
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true
                };
                string json = JsonSerializer.Serialize(worklist, options);

                // If we're editing an existing worklist and the name hasn't changed, overwrite it
                if (!_isNewList && !string.IsNullOrEmpty(_currentWorklistFile) && IsSavedAs(_currentWorklistFile, name))
                {
                    FilesystemUtil.WriteAllTextSafe(_currentWorklistFile, json);
                }
                else // Otherwise create a new file
                {
                    string filename = $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.json";
                    string filePath = Path.Combine(WorklistDirectory, filename);

                    FilesystemUtil.WriteAllTextSafe(filePath, json);

                    // Update tracking for the current file
                    _currentWorklistFile = filePath;
                    _isNewList = false;
                }

                // Reload the worklists to include the newly saved one
                LoadSavedWorklists();

                // Reset the export name only if it's a new list
                if (_isNewList)
                {
                    exportWorklistName = "";
                }
            }
            catch (Exception ex)
            {
                // Handle serialization/file writing errors
                Svc.Log.Error($"Error exporting worklist: {ex.Message}");
            }
        }

        // 比檔案裡存的名稱，不比檔名：名稱本身可以有底線，只看「名稱_時間」的開頭會把「AB」當成「AB_C」的檔蓋掉。
        private static bool IsSavedAs(string file, string name)
        {
            try
            {
                return ParseWorklist(File.ReadAllText(file))?.Name == name;
            }
            catch (Exception)
            {
                return false; // 讀不到就另存新檔，不覆寫。
            }
        }

        // Helper method to find a worklist file based on name and creation date
        private string FindWorklistFile(SavedWorklist worklist)
        {
            if (worklist == null) return string.Empty;

            var files = Directory.GetFiles(WorklistDirectory, $"{worklist.Name}_*.json");
            foreach (var file in files)
            {
                try
                {
                    var fileWorklist = ParseWorklist(File.ReadAllText(file));

                    if (fileWorklist != null &&
                        fileWorklist.Name == worklist.Name &&
                        fileWorklist.CreatedAt == worklist.CreatedAt)
                    {
                        return file;
                    }
                }
                catch
                {
                    // If we can't deserialize, just continue
                    continue;
                }
            }
            return string.Empty;
        }

        // Import a worklist from the saved list
        private void ImportWorklist(SavedWorklist worklist)
        {
            if (worklist == null || worklist.Entries == null)
                return;

            // Store the worklist to be imported temporarily
            _worklistToImport = worklist;

            // Ask for confirmation if there are items in the current worklist
            if (C.workList.Count > 0)
            {
                _importConfirmationOpen = true;
                ImGui.OpenPopup("Import Confirmation");
            }
            else
            {
                // If worklist is empty, just import directly
                ApplyImport(worklist);

                // Track that we're now editing an imported list
                _isNewList = false;

                // Find and set the current file for later save operations
                _currentWorklistFile = FindWorklistFile(worklist);
                if (!string.IsNullOrEmpty(_currentWorklistFile))
                {
                    exportWorklistName = worklist.Name;
                }
            }
        }

        // Apply the import after confirmation
        private void ApplyImport(SavedWorklist worklist)
        {
            if (worklist == null || worklist.Entries == null)
                return;

            // Replace the current worklist with the imported one
            C.workList.Clear();

            // 再整理一次是為了拿到新物件：排程會遞減次數，不可改到 savedWorklists 裡的那一份。
            foreach (var entry in LeveEntry.Sanitize(worklist.Entries))
            {
                // Ensure the leve exists in the dictionary before adding it
                if (LeveDictionary.ContainsKey(entry.LeveID))
                {
                    C.workList.Add(entry);
                }
            }

            // If this is from the clipboard import, update the name field for saving
            if (worklist == _clipboardWorklist)
            {
                exportWorklistName = worklist.Name;
                _isNewList = true; // This is technically a new list since it's from clipboard
                _currentWorklistFile = string.Empty;
                _clipboardWorklist = null;
            }
            else
            {
                // For saved worklists, set up proper editing state
                _isNewList = false;
                exportWorklistName = worklist.Name;
                _currentWorklistFile = FindWorklistFile(worklist);
            }

            C.Save();
        }

        // Import from clipboard
        private void ImportFromClipboard()
        {
            try
            {
                string clipboardText = ImGui.GetClipboardText();
                if (string.IsNullOrWhiteSpace(clipboardText))
                {
                    return;
                }

                var worklist = ParseWorklist(clipboardText);
                if (worklist == null)
                {
                    return;
                }

                // Store the clipboard worklist temporarily
                _clipboardWorklist = worklist;

                // Ask for confirmation if there are items in the current worklist
                if (C.workList.Count > 0)
                {
                    _clipboardImportConfirmationOpen = true;
                    ImGui.OpenPopup("Clipboard Import Confirmation");
                }
                else
                {
                    // If worklist is empty, just import directly
                    ApplyImport(worklist);
                    _isNewList = true;
                    exportWorklistName = worklist.Name;
                }
            }
            catch (Exception ex)
            {
                // Handle deserialization errors
                Svc.Log.Error($"Error importing worklist from clipboard: {ex.Message}");
            }
        }

        // Delete a saved worklist
        private void DeleteWorklist(int index)
        {
            if (index < 0 || index >= savedWorklists.Count)
                return;

            var worklist = savedWorklists[index];

            try
            {
                // Find the file associated with this worklist
                string fileToDelete = FindWorklistFile(worklist);

                if (!string.IsNullOrEmpty(fileToDelete))
                {
                    File.Delete(fileToDelete);

                    // If we're currently editing this worklist, reset to new list mode
                    if (!_isNewList && _currentWorklistFile == fileToDelete)
                    {
                        _isNewList = true;
                        _currentWorklistFile = string.Empty;
                        exportWorklistName = string.Empty;
                    }
                }

                // Remove from our list and refresh
                LoadSavedWorklists();

                // Reset selection if needed
                if (selectedWorklistIndex >= savedWorklists.Count)
                {
                    selectedWorklistIndex = -1;
                }
            }
            catch (Exception ex)
            {
                // Handle file deletion errors
                Svc.Log.Error($"Error deleting worklist: {ex.Message}");
            }
        }

        // Open the worklists folder in file explorer
        private void OpenWorklistFolder()
        {
            try
            {
                // Ensure the directory exists before trying to open it
                if (!Directory.Exists(WorklistDirectory))
                {
                    Directory.CreateDirectory(WorklistDirectory);
                }

                // Launch the file explorer with the worklists directory
                Process.Start("explorer.exe", WorklistDirectory);
            }
            catch (Exception ex)
            {
                // Handle any errors that might occur when trying to open the folder
                Svc.Log.Error($"Error opening worklists folder: {ex.Message}");
            }
        }

        // Get filtered worklists based on search term
        private List<SavedWorklist> GetFilteredWorklists()
        {
            if (string.IsNullOrWhiteSpace(_worklistSearchFilter))
            {
                return savedWorklists;
            }

            string searchTerm = _worklistSearchFilter.ToLower();

            return savedWorklists
                .Where(w => w.Name.ToLower().Contains(searchTerm) ||
                            w.CreatedAt.ToString("yyyy-MM-dd HH:mm").ToLower().Contains(searchTerm))
                .ToList();
        }

        // Method to save worklists to file
        private void SaveWorklistsToFile()
        {
            try
            {
                // Serialize worklist with nice formatting
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true
                };
                string json = JsonSerializer.Serialize(savedWorklists, options);
                
                string filePath = Path.Combine(WorklistDirectory, "saved_worklists.json");
                FilesystemUtil.WriteAllTextSafe(filePath, json);
            }
            catch (Exception ex)
            {
                // Handle serialization/file writing errors
                Svc.Log.Error($"Failed to save worklists to file: {ex.Message}");
            }
        }
        
        // Method to copy the current worklist as formatted JSON to clipboard
        private void CopyWorklistAsJson()
        {
            if (C.workList.Count == 0)
                return;
                
            try
            {
                // Create a temporary worklist with current data and nice name
                var currentTime = DateTime.Now;
                string defaultName = $"Worklist_{currentTime:yyyyMMdd}";
                
                var worklist = new SavedWorklist
                {
                    Name = !string.IsNullOrWhiteSpace(exportWorklistName) ? exportWorklistName : defaultName,
                    CreatedAt = currentTime,
                    Entries = C.workList.ToList() // Create a copy of the current worklist
                };
                
                // Serialize
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true
                };
                string json = JsonSerializer.Serialize(worklist, options);
                
                // Copy to clipboard
                ImGui.SetClipboardText(json);
                
                // Log success message
                Svc.Log.Info("Worklist copied to clipboard as JSON");
            }
            catch (Exception ex)
            {
                // Handle serialization errors
                Svc.Log.Error($"Failed to copy worklist as JSON: {ex.Message}");
            }
        }

        // Method to copy the worklist in a format compatible with Artisan
        private void CopyToArtisan()
        {
            if (C.workList.Count == 0)
                return;
                
            string importString = "Items : \n";

            foreach (var kdp in LeveDictionary)
            {
                var leveID = kdp.Key;
                var jobType = kdp.Value.JobAssignmentType;

                var itemId = CraftDictionary[leveID].ItemID;
                var itemName = CraftDictionary[leveID].ItemName;
                var itemAmount = CraftDictionary[leveID].TurninAmount;

                if (!C.workList.Any(x => x.LeveID == leveID))
                {
                    continue;
                }
                if (!CraftFisherJobs.Contains(jobType))
                {
                    continue;
                }

                var WorklistInput = C.workList.Where(x => x.LeveID == leveID).FirstOrDefault();
                var InputAmount = WorklistInput.InputValue;
                var AmountNeeded = InputAmount * itemAmount;

                string temp = $"{AmountNeeded}x {itemName}\n";

                importString += temp;
            }

            ImGui.SetClipboardText($"{importString}");
            
            // Log success message
            Svc.Log.Info("Worklist copied to clipboard for Artisan");
        }

        #endregion

        #region UI Components and Drawing

        // Used for the navmesh button
        private static string buttonText = "Need Navmesh Installed";
        private static float lastClickTime = 0f;
        private const float resetDelay = 2.0f; // 2 seconds delay

        public static void WorklistMode(WorkListUi currentInstance)
        {
            #region Main Menu Buttons

            // Get font scaling metrics
            float textLineHeight = ImGui.GetTextLineHeight();
            float fontScale = ImGui.GetIO().FontGlobalScale;
            float scaledSpacing = ImGui.GetStyle().ItemSpacing.Y * fontScale;

            // Get theme setting (but don't re-apply window styles - those are set by Draw method)
            bool usingIceTheme = C.UseIceTheme;
            
            // Add navigation buttons to other windows at the top
            if (usingIceTheme)
            {
                int navigationBtnStyleCount = ThemeHelper.PushButtonStyle();
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);
                
                float navButtonHeight = textLineHeight * 1.5f;
                float btnPadding = 8f.Scale();
                float mainBtnWidth = ImGui.CalcTextSize("Main Window".Loc()).X + btnPadding * 2;
                float gatherBtnWidth = ImGui.CalcTextSize("Priority Leve Grind Window".Loc()).X + btnPadding * 2;
                
                // Left-aligned buttons
                ImGui.BeginGroup();

                // Start and Stop buttons 
                using (ImRaii.Disabled(SchedulerMain.AreWeTicking))
                {
                    if (!P.navmesh.Ready)
                    {
                        // Check if button is clicked
                        if (ImGui.Button(buttonText.Loc(), new Vector2(gatherBtnWidth / 2, navButtonHeight)))
                        {
                            ImGui.SetClipboardText(IPC.NavmeshIPC.Repo);
                            buttonText = "Copied to Clipboard";
                            lastClickTime = (float)ImGui.GetTime(); // Store the current ImGui time
                        }

                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        {
                            // 這裡還在 ImRaii.Disabled 區段內，不把 Alpha 推回 1 說明框會跟著變淡。
                            using var tooltipAlpha = ImRaii.PushStyle(ImGuiStyleVar.Alpha, 1f);
                            ImGui.BeginTooltip();
                            ImGui.Text("Press the button to copy the repo to your clipboard".Loc());
                            ImGui.EndTooltip();
                        }

                        // Check if the delay has passed and revert the text
                        if (buttonText == "Copied to Clipboard" && (ImGui.GetTime() - lastClickTime) >= resetDelay)
                        {
                            buttonText = "Need Navmesh Installed";
                        }
                    }
                    else if (P.navmesh.Ready)
                    {
                        if (ImGui.Button("Start".Loc(), new Vector2(gatherBtnWidth / 2, navButtonHeight)))
                        {
                            SchedulerMain.WorkListMode = true;
                            SchedulerMain.EnablePlugin();
                        }
                    }
                }
                ImGui.SameLine();
                using (ImRaii.Disabled(!SchedulerMain.AreWeTicking))
                {
                    if (ImGui.Button("Stop".Loc(), new Vector2(gatherBtnWidth / 2, navButtonHeight)))
                    {
                        SchedulerMain.StopByUser();
                    }
                }

                if (ImGui.Button("Main Window".Loc(), new Vector2(mainBtnWidth, navButtonHeight)))
                {
                    P.mainWindow.IsOpen = true;
                }
                
                ImGui.SameLine();
                
                if (ImGui.Button("Priority Leve Grind Window".Loc(), new Vector2(gatherBtnWidth, navButtonHeight)))
                {
                    P.gatherModeUi.IsOpen = true;
                }

                ImGui.EndGroup();
                
                // Right-aligned allowances info
                float windowWidth = ImGui.GetWindowWidth();
                string allowancesInfo = "Allowances: ??/100 | Next in: ??".Loc(Allowances, NextAllowances.ToString("hh':'mm':'ss"));
                float infoWidth = ImGui.CalcTextSize(allowancesInfo).X;
                
                // Increased padding to prevent text from being cut off
                float extraPadding = 20f.Scale();
                ImGui.SameLine(windowWidth - infoWidth - btnPadding - extraPadding);
                
                // Add ice theme styling for the text
                int textStyleCount = ThemeHelper.PushHeadingTextStyle();
                ImGui.Text(allowancesInfo);
                ImGui.PopStyleColor(textStyleCount);
                
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(navigationBtnStyleCount);
            }
            else
            {
                float navButtonHeight = textLineHeight * 1.5f;
                float btnPadding = 8f.Scale();
                float mainBtnWidth = ImGui.CalcTextSize("Main Window".Loc()).X + btnPadding * 2;
                float gatherBtnWidth = ImGui.CalcTextSize("Priority Leve Grind Window".Loc()).X + btnPadding * 2;

                // Left-aligned buttons

                ImGui.BeginGroup();
                // Start and Stop buttons 
                using (ImRaii.Disabled(SchedulerMain.AreWeTicking))
                {
                    if (!P.navmesh.Ready)
                    {
                        // Check if button is clicked
                        if (ImGui.Button(buttonText.Loc(), new Vector2(gatherBtnWidth / 2, navButtonHeight)))
                        {
                            ImGui.SetClipboardText(IPC.NavmeshIPC.Repo);
                            buttonText = "Copied to Clipboard";
                            lastClickTime = (float)ImGui.GetTime(); // Store the current ImGui time
                        }

                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        {
                            using var tooltipAlpha = ImRaii.PushStyle(ImGuiStyleVar.Alpha, 1f);
                            ImGui.BeginTooltip();
                            ImGui.Text("Press the button to copy the repo to your clipboard".Loc());
                            ImGui.EndTooltip();
                        }

                        // Check if the delay has passed and revert the text
                        if (buttonText == "Copied to Clipboard" && (ImGui.GetTime() - lastClickTime) >= resetDelay)
                        {
                            buttonText = "Need Navmesh Installed";
                        }
                    }
                    else if (P.navmesh.Ready)
                    {
                        if (ImGui.Button("Start".Loc(), new Vector2(gatherBtnWidth / 2, navButtonHeight)))
                        {
                            SchedulerMain.WorkListMode = true;
                            SchedulerMain.EnablePlugin();
                        }
                    }
                }
                ImGui.SameLine();
                using (ImRaii.Disabled(!SchedulerMain.AreWeTicking))
                {
                    if (ImGui.Button("Stop".Loc(), new Vector2(gatherBtnWidth / 2, navButtonHeight)))
                    {
                        SchedulerMain.StopByUser();
                    }
                }
                if (ImGui.Button("Main Window".Loc(), new Vector2(mainBtnWidth, navButtonHeight)))
                {
                    P.mainWindow.IsOpen = true;
                }
                
                ImGui.SameLine();
                
                if (ImGui.Button("Priority Leve Grind Window".Loc(), new Vector2(gatherBtnWidth, navButtonHeight)))
                {
                    P.gatherModeUi.IsOpen = true;
                }

                ImGui.EndGroup();
                
                // Right-aligned allowances info
                float windowWidth = ImGui.GetWindowWidth();
                string allowancesInfo = "Allowances: ??/100 | Next in: ??".Loc(Allowances, NextAllowances.ToString("hh':'mm':'ss"));
                float infoWidth = ImGui.CalcTextSize(allowancesInfo).X;
                
                // Increased padding to prevent text from being cut off
                float extraPadding = 20f.Scale();
                ImGui.SameLine(windowWidth - infoWidth - btnPadding - extraPadding);
                ImGui.Text(allowancesInfo);
            }
            
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            
            ImGui.Text("Amount of Accepted Leves: ??".Loc(GetNumAcceptedLeveQuests()));

            #endregion

            // Apply control styling for checkboxes via scope to ensure cleanup
            if (usingIceTheme)
            {
                int styleCount = ThemeHelper.PushControlStyle();
                ImGui.Checkbox("###ChilledLevesKeepList", ref SchedulerMain.KeepLeves);
                ImGui.PopStyleColor(styleCount);
            }
            else
            {
            ImGui.Checkbox("###ChilledLevesKeepList", ref SchedulerMain.KeepLeves);
            }
            
            ImGui.SameLine();
            ImGui.Text("Keep list after completion?".Loc());
            
            if (usingIceTheme)
            {
                int styleCount = ThemeHelper.PushControlStyle();
                ImGui.Checkbox("###Delay grabbing leves", ref C.IncreaseDelay);
                ImGui.PopStyleColor(styleCount);
            }
            else
            {
            ImGui.Checkbox("###Delay grabbing leves", ref C.IncreaseDelay);
            }
            
            ImGui.SameLine();
            ImGui.Text("Increase delay between leves".Loc());
            
            if (usingIceTheme)
            {
                int styleCount = ThemeHelper.PushControlStyle();
                ImGui.Checkbox("###GrabMultiLeve", ref C.GrabMulti);
                ImGui.PopStyleColor(styleCount);
            }
            else
            {
            ImGui.Checkbox("###GrabMultiLeve", ref C.GrabMulti);
            }
            
            ImGui.SameLine();
            ImGui.Text("Grab multiple leve's from vendor".Loc());

            if (usingIceTheme)
            {
                int styleCount = ThemeHelper.PushControlStyle();
                ImGui.Checkbox("###RepeatLastLeve", ref C.RepeatLastLeve);
                ImGui.PopStyleColor(styleCount);
            }
            else
            {
                ImGui.Checkbox("###RepeatLastLeve", ref C.RepeatLastLeve);
            }

            ImGui.SameLine();
            ImGui.Text("Repeat Last Leve".Loc());

            // Create a row of buttons for different actions
            float buttonSpacing = 10f.Scale();
            float availWidth = ImGui.GetContentRegionAvail().X;
            float buttonHeight = textLineHeight * 1.5f;

            // Artisan export button
            string artisanPreCraft = "Artisan Pre-Crafts".Loc();
            var artisanPCbuttonSize = ImGui.CalcTextSize(artisanPreCraft);
            float artisanPCBtnWidth = artisanPCbuttonSize.X + ImGui.GetStyle().FramePadding.X * 2 * fontScale;

            // Artisan export button
            string artisanFinal = "Artisan Final Items".Loc();
            var buttonSize = ImGui.CalcTextSize(artisanFinal);
            float artisanFinalBtnWidth = buttonSize.X + ImGui.GetStyle().FramePadding.X * 2 * fontScale;

            // Teamcraft List button
            string teamcraftList = "Teamcraft Link".Loc();
            var tcbuttonSize = ImGui.CalcTextSize(teamcraftList);
            float tcBtnWidth = tcbuttonSize.X + ImGui.GetStyle().FramePadding.X * 2 * fontScale;

            // Import/Export button
            string importExport = "Import/Export Worklists".Loc();
            var ieBtnSize = ImGui.CalcTextSize(importExport);
            float ieBtnWidth = ieBtnSize.X + ImGui.GetStyle().FramePadding.X * 2 * fontScale;
            
            // Calculate button widths to fit the row
            float totalBtnWidth = artisanPCBtnWidth + artisanFinalBtnWidth + tcBtnWidth + ieBtnWidth + buttonSpacing;
            float leftPadding = (availWidth - totalBtnWidth) / 2; 
            
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + leftPadding);

            void ExportButtons()
            {
                // Artisan Pre-Crafts button
                if (ImGui.Button(artisanPreCraft, new Vector2(artisanPCBtnWidth, buttonHeight)))
                {
                    AllItems.Clear();
                    ArtisanPreCrafts.Clear();
                    ArtisanFinalCrafts.Clear();

                    ExportPreCrafts();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.Text(("Exports the items you need as a \"Pre-craft Items\" list. \n" +
                               "Does not include Final Items").Loc());
                    ImGui.EndTooltip();
                }

                ImGui.SameLine(0, buttonSpacing);

                // Copy to Artisan button
                if (ImGui.Button(artisanFinal, new Vector2(artisanFinalBtnWidth, buttonHeight)))
                {
                    currentInstance.CopyToArtisan();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.Text(("Exports the items you need as a \"Final Items\" list. \n" +
                               "Does not include Pre-Crafts").Loc());
                    ImGui.EndTooltip();
                }

                ImGui.SameLine(0, buttonSpacing);

                if (ImGui.Button(teamcraftList, new Vector2(tcBtnWidth, buttonHeight)))
                {
                    ExportSelectedListToTC();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.Text("Copy Teamcraft Link".Loc());
                    ImGui.EndTooltip();
                }

                ImGui.SameLine(0, buttonSpacing);

                // Import/Export toggle button
                if (ImGui.Button(importExport, new Vector2(ieBtnWidth, buttonHeight)))
                {
                    currentInstance.showImportExport = !currentInstance.showImportExport;

                    // Load saved worklists when opening the section
                    if (currentInstance.showImportExport)
                    {
                        currentInstance.LoadSavedWorklists();
                    }
                }
            }
            
            if (usingIceTheme)
            {
                int btnStyleCount = ThemeHelper.PushButtonStyle();
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);

                ExportButtons();
                
                // Pop button styling
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(btnStyleCount);
            }
            else
            {
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);

                ExportButtons();
                
                // Pop button styling
                ImGui.PopStyleVar();
            }
            
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.Text("Save and load worklists from JSON files".Loc());
                ImGui.EndTooltip();
            }
            
            // Import/Export section
            if (currentInstance.showImportExport)
            {
                ImGui.Spacing();
                ImGui.Separator();
                ImGui.Spacing();

                // Create tabbed interface for import/export functionality
                if (usingIceTheme)
                {
                    int tabStyleCount = ThemeHelper.PushHeaderStyle();
                    
                    if (ImGui.BeginTabBar("ImportExportTabs", ImGuiTabBarFlags.None))
                    {
                        // Save tab
                        if (ImGui.BeginTabItem("Active Worklist".Loc() + "###ActiveWorklistTab"))
                        {
                            DrawSaveWorklistSection(currentInstance, textLineHeight, usingIceTheme);
                            ImGui.EndTabItem();
                        }
                        
                        // Load tab
                        if (ImGui.BeginTabItem("Saved Worklists".Loc() + "###SavedWorklistsTab"))
                        {
                            DrawSavedWorklistsSection(currentInstance, textLineHeight, usingIceTheme);
                            ImGui.EndTabItem();
                        }
                        
                        // Import tab
                        if (ImGui.BeginTabItem("Import".Loc() + "###ImportTab"))
                        {
                            DrawImportSection(currentInstance, textLineHeight, usingIceTheme);
                            ImGui.EndTabItem();
                        }
                        
                        ImGui.EndTabBar();
                    }
                    
                    ImGui.PopStyleColor(tabStyleCount);
                }
                else
                {
                    if (ImGui.BeginTabBar("ImportExportTabs", ImGuiTabBarFlags.None))
                    {
                        // Save tab
                        if (ImGui.BeginTabItem("Active Worklist".Loc() + "###ActiveWorklistTab"))
                        {
                            DrawSaveWorklistSection(currentInstance, textLineHeight, usingIceTheme);
                            ImGui.EndTabItem();
                        }
                        
                        // Load tab
                        if (ImGui.BeginTabItem("Saved Worklists".Loc() + "###SavedWorklistsTab"))
                        {
                            DrawSavedWorklistsSection(currentInstance, textLineHeight, usingIceTheme);
                            ImGui.EndTabItem();
                        }
                        
                        // Import tab
                        if (ImGui.BeginTabItem("Import".Loc() + "###ImportTab"))
                        {
                            DrawImportSection(currentInstance, textLineHeight, usingIceTheme);
                            ImGui.EndTabItem();
                        }
                        
                        ImGui.EndTabBar();
                    }
                }
                
                ImGui.Spacing();
                ImGui.Separator();
            }

            // Confirmation popup for regular import
            bool importConfirmOpen = currentInstance._importConfirmationOpen;
            if (ImGui.BeginPopupModal("Import Confirmation", ref importConfirmOpen, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar))
            {
                currentInstance._importConfirmationOpen = importConfirmOpen;
                
                ImGui.Text("This will replace your current worklist. Are you sure?".Loc());
                if (currentInstance._worklistToImport != null)
                {
                    ImGui.TextColored(new Vector4(0.9f, 0.9f, 0.3f, 1.0f), 
                        "Importing: ?? (?? items)".Loc(currentInstance._worklistToImport.Name, currentInstance._worklistToImport.Entries.Count));
                }
                ImGui.Separator();
                
                ImGui.Spacing();
                
                float popupWidth = ImGui.GetWindowWidth();
                float buttonWidth = (popupWidth - 30) / 2;
                
                if (usingIceTheme)
                {
                    int btnPopupStyleCount = ThemeHelper.PushButtonStyle();
                    ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);
                    
                    if (ImGui.Button("Cancel".Loc(), new Vector2(buttonWidth, 0)))
                    {
                        currentInstance._worklistToImport = null;
                        currentInstance._importConfirmationOpen = false;
                        ImGui.CloseCurrentPopup();
                    }
                    
                    ImGui.SameLine();
                    
                    if (ImGui.Button("Import".Loc(), new Vector2(buttonWidth, 0)))
                    {
                        if (currentInstance._worklistToImport != null)
                        {
                            currentInstance.ApplyImport(currentInstance._worklistToImport);
                            currentInstance._worklistToImport = null;
                        }
                        currentInstance._importConfirmationOpen = false;
                        ImGui.CloseCurrentPopup();
                    }
                    
                    ImGui.PopStyleVar();
                    ImGui.PopStyleColor(btnPopupStyleCount);
                }
                else
                {
                    if (ImGui.Button("Cancel".Loc(), new Vector2(buttonWidth, 0)))
                    {
                        currentInstance._worklistToImport = null;
                        currentInstance._importConfirmationOpen = false;
                        ImGui.CloseCurrentPopup();
                    }
                    
                    ImGui.SameLine();
                    
                    if (ImGui.Button("Import".Loc(), new Vector2(buttonWidth, 0)))
                    {
                        if (currentInstance._worklistToImport != null)
                        {
                            currentInstance.ApplyImport(currentInstance._worklistToImport);
                            currentInstance._worklistToImport = null;
                        }
                        currentInstance._importConfirmationOpen = false;
                        ImGui.CloseCurrentPopup();
                    }
                }
                
                ImGui.EndPopup();
            }
            else if (currentInstance._importConfirmationOpen)
            {
                // If the popup should be open but isn't showing, open it
                ImGui.OpenPopup("Import Confirmation");
            }

            // Confirmation popup for clipboard import
            bool clipboardImportConfirmOpen = currentInstance._clipboardImportConfirmationOpen;
            if (ImGui.BeginPopupModal("Clipboard Import Confirmation", ref clipboardImportConfirmOpen, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar))
            {
                currentInstance._clipboardImportConfirmationOpen = clipboardImportConfirmOpen;
                
                ImGui.Text("This will replace your current worklist with data from clipboard. Continue?".Loc());
                if (currentInstance._clipboardWorklist != null)
                {
                    ImGui.TextColored(new Vector4(0.9f, 0.9f, 0.3f, 1.0f),
                        "Importing: ?? (?? items)".Loc(currentInstance._clipboardWorklist.Name, currentInstance._clipboardWorklist.Entries.Count));
                }
                ImGui.Separator();

                ImGui.Spacing();

                float popupWidth = ImGui.GetWindowWidth();
                float buttonWidth = (popupWidth - 30) / 2;

                if (usingIceTheme)
                {
                    int btnPopupStyleCount = ThemeHelper.PushButtonStyle();
                    ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);

                    if (ImGui.Button("Cancel".Loc(), new Vector2(buttonWidth, 0)))
                    {
                        currentInstance._clipboardWorklist = null;
                        currentInstance._clipboardImportConfirmationOpen = false;
                        ImGui.CloseCurrentPopup();
                    }

                    ImGui.SameLine();

                    if (ImGui.Button("Import".Loc(), new Vector2(buttonWidth, 0)))
                    {
                        if (currentInstance._clipboardWorklist != null)
                        {
                            currentInstance.ApplyImport(currentInstance._clipboardWorklist);
                        }
                        currentInstance._clipboardImportConfirmationOpen = false;
                        ImGui.CloseCurrentPopup();
                    }

                    ImGui.PopStyleVar();
                    ImGui.PopStyleColor(btnPopupStyleCount);
                }
                else
                {
                    if (ImGui.Button("Cancel".Loc(), new Vector2(buttonWidth, 0)))
                    {
                        currentInstance._clipboardWorklist = null;
                        currentInstance._clipboardImportConfirmationOpen = false;
                        ImGui.CloseCurrentPopup();
                    }

                    ImGui.SameLine();

                    if (ImGui.Button("Import".Loc(), new Vector2(buttonWidth, 0)))
                    {
                        if (currentInstance._clipboardWorklist != null)
                        {
                            currentInstance.ApplyImport(currentInstance._clipboardWorklist);
                        }
                        currentInstance._clipboardImportConfirmationOpen = false;
                        ImGui.CloseCurrentPopup();
                    }
                }

                ImGui.EndPopup();
            }
            else if (currentInstance._clipboardImportConfirmationOpen)
            {
                ImGui.OpenPopup("Clipboard Import Confirmation");
            }
            
            ImGui.Spacing();
            ImGui.Spacing();
            
            // Worklist table
            // Calculate column widths based on font metrics
            float baseColumnWidth = textLineHeight * 3;
            float col0Width = Math.Max(50, baseColumnWidth);  // Level column
            float col1Width = Math.Max(200, textLineHeight * 12);  // Leve name
            float col2Width = Math.Max(75, textLineHeight * 5);  // Run amount
            float col3Width = Math.Max(200, textLineHeight * 12);  // Item turnin
            float col4Width = Math.Max(50, baseColumnWidth);  // Need
            float col5Width = Math.Max(50, baseColumnWidth);  // Have
            float col6Width = Math.Max(70, textLineHeight * 4);  // Remove

            // Begin the worklist table with themed headers
            if (usingIceTheme)
            {
                // Apply child background
                int childStyleCount = ThemeHelper.PushChildStyle();
                
                // Apply table headers styling
                ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, ThemeHelper.DeepIceBlue);
                int headerStyleCount = ThemeHelper.PushHeaderStyle();

                // BeginTable 回 false 時也要彈：推彈不可只放在 true 分支裡。
                var workshopTableOpen = ImGui.BeginTable($"Workshop List", 7, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.Reorderable);
                if (workshopTableOpen)
                {
                    ImGui.TableSetupColumn("Level".Loc() + "###CrafterLevels", ImGuiTableColumnFlags.WidthFixed, col0Width);
                    ImGui.TableSetupColumn("Leve Name".Loc() + "###CrafterLeveNames", ImGuiTableColumnFlags.WidthFixed, col1Width);
                    ImGui.TableSetupColumn("Run Amount".Loc() + "###CrafterRunAmounts", ImGuiTableColumnFlags.WidthFixed, col2Width);
                    ImGui.TableSetupColumn("Item Turnin".Loc() + "###CrafterTurninItems", ImGuiTableColumnFlags.WidthFixed, col3Width);
                    ImGui.TableSetupColumn("Need".Loc() + "###CrafterAmountNecessary", ImGuiTableColumnFlags.WidthFixed, col4Width);
                    ImGui.TableSetupColumn("Have".Loc() + "###CrafterCompleteCheck", ImGuiTableColumnFlags.WidthFixed, col5Width);
                    ImGui.TableSetupColumn("Remove".Loc() + "###CrafterLevesRemoveWorkList", ImGuiTableColumnFlags.WidthFixed, col6Width);

                    ImGui.TableHeadersRow();
                }

                ImGui.PopStyleColor(headerStyleCount + 1);

                if (workshopTableOpen)
                {
                    DrawWorklistRows(textLineHeight, fontScale, usingIceTheme);
                    
                    ImGui.EndTable();
                }
                
                ImGui.PopStyleColor(childStyleCount);
            }
            else
            {
                if (ImGui.BeginTable($"Workshop List", 7, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.Reorderable))
                {
                    ImGui.TableSetupColumn("Level".Loc() + "###CrafterLevels", ImGuiTableColumnFlags.WidthFixed, col0Width);
                    ImGui.TableSetupColumn("Leve Name".Loc() + "###CrafterLeveNames", ImGuiTableColumnFlags.WidthFixed, col1Width);
                    ImGui.TableSetupColumn("Run Amount".Loc() + "###CrafterRunAmounts", ImGuiTableColumnFlags.WidthFixed, col2Width);
                    ImGui.TableSetupColumn("Item Turnin".Loc() + "###CrafterTurninItems", ImGuiTableColumnFlags.WidthFixed, col3Width);
                    ImGui.TableSetupColumn("Need".Loc() + "###CrafterAmountNecessary", ImGuiTableColumnFlags.WidthFixed, col4Width);
                    ImGui.TableSetupColumn("Have".Loc() + "###CrafterCompleteCheck", ImGuiTableColumnFlags.WidthFixed, col5Width);
                    ImGui.TableSetupColumn("Remove".Loc() + "###CrafterLevesRemoveWorkList", ImGuiTableColumnFlags.WidthFixed, col6Width);
                    
                    ImGui.TableHeadersRow();
                    
                    DrawWorklistRows(textLineHeight, fontScale, usingIceTheme);
                    
                    ImGui.EndTable();
                }
            }
        }

        // 每幀重用的「工作清單理符 → 第一筆項目」索引：取代對字典每一筆做 workList.Any（每筆一個閉包＋委派）。
        // 列序照舊跟字典走（表的列順序）。只在 Draw 裡用。
        private static readonly Dictionary<uint, LeveEntry> worklistIndex = new();

        private static void DrawWorklistRows(float textLineHeight, float fontScale, bool usingIceTheme)
        {
            worklistIndex.Clear();
            foreach (var entry in C.workList)
                worklistIndex.TryAdd(entry.LeveID, entry);

            foreach (var kdp in LeveDictionary)
            {
                var leveID = kdp.Key;
                if (!worklistIndex.TryGetValue(leveID, out var WorklistInput))
                {
                    continue;
                }

                var leveLevel = kdp.Value.Level;
                var leveName = kdp.Value.LeveName;
                var jobAssignment = kdp.Value.JobAssignmentType;
                var jobIcon = LeveTypeDict[jobAssignment].AssignmentIcon;

                ImGui.TableNextRow();

                // Column 0 | Level Column
                ImGui.PushID((int)leveID);
                ImGui.TableSetColumnIndex(0);
                CenterText($"{leveLevel}");

                // Column 1 | JobIcon + Leve Name
                ImGui.TableNextColumn();
                // Scale icon size based on text line height
                float iconSize = Math.Max(25, textLineHeight * 1.5f);
                ImGui.Image(jobIcon.GetWrapOrEmpty().Handle, new Vector2(iconSize, iconSize));
                ImGui.SameLine(0, 5f.Scale());
                ImGui.AlignTextToFramePadding();
                CenterTextInHeight($"{leveName}");

                // Column 2 | Amount to Run
                ImGui.TableNextColumn();
                var input = WorklistInput.InputValue;

                float availableWidth = ImGui.GetContentRegionAvail().X;

                // Apply slider styling for ice theme
                if (usingIceTheme)
                {
                    int sliderStyleCount = ThemeHelper.PushControlStyle();
                    ImGui.PushStyleColor(ImGuiCol.SliderGrab, ThemeHelper.IceBlue);
                    ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, ThemeHelper.FrostWhite);

                    ImGui.SetNextItemWidth(availableWidth);
                    ImGui.SliderInt("###RunAmountSlider", ref input, 1, 100);

                    ImGui.PopStyleColor(sliderStyleCount + 2);
                }
                else
                {
                    ImGui.SetNextItemWidth(availableWidth);
                    ImGui.SliderInt("###RunAmountSlider", ref input, 1, 100);
                }

                if (input < 1)
                    input = 1;
                else if (input > 100)
                    input = 100;
                if (WorklistInput.InputValue != input)
                {
                    WorklistInput.InputValue = input;
                    C.Save();
                }

                if (CraftFisherJobs.Contains(jobAssignment))
                {
                    var ItemImage = CraftDictionary[leveID].ItemIcon.GetWrapOrEmpty();
                    var itemName = CraftDictionary[leveID].ItemName;
                    var itemNeed = CraftDictionary[leveID].TurninAmount;
                    var itemId = CraftDictionary[leveID].ItemID;

                    // Column 3 | Item Turnin
                    ImGui.TableNextColumn();
                    ImGui.Image(ItemImage.Handle, new Vector2(iconSize, iconSize));
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        ImGui.Image(ItemImage.Handle, new Vector2(iconSize * 2, iconSize * 2));
                        ImGui.EndTooltip();
                    }
                    ImGui.SameLine(0, 5f.Scale());
                    ImGui.AlignTextToFramePadding();
                    CenterTextInHeight($"{itemName}");
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                    {
                        ImGui.SetClipboardText(itemName);
                    }
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        ImGui.Text("Left click to copy item to clipboard".Loc());
                        ImGui.EndTooltip();
                    }

                    // Column 4 | Need
                    ImGui.TableNextColumn();
                    int needAmount = WorklistInput.InputValue * itemNeed;
                    if (needAmount < 0)
                        needAmount = 0;
                    CenterText(needAmount.ToString());

                    // Column 5 | Have
                    ImGui.TableNextColumn();
                    var haveAmount = GetItemCount((int)itemId);
                    var isEnough = (haveAmount >= needAmount);

                    FancyCheckmark(isEnough);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        ImGui.Text("Have: ??".Loc(haveAmount));
                        ImGui.EndTooltip();
                    }
                }

                // Column 6 | Remove Button
                ImGui.TableSetColumnIndex(6);

                if (usingIceTheme)
                {
                    int btnRemoveStyleCount = ThemeHelper.PushButtonStyle();
                    ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);

                    if (ImGuiEx.IconButton(FontAwesomeIcon.Trash, "Remove From LeveList"))
                    {
                        C.workList.Remove(WorklistInput);
                        C.Save();
                    }

                    ImGui.PopStyleVar();
                    ImGui.PopStyleColor(btnRemoveStyleCount);
                }
                else
                {
                    if (ImGuiEx.IconButton(FontAwesomeIcon.Trash, "Remove From LeveList"))
                    {
                        C.workList.Remove(WorklistInput);
                        C.Save();
                    }
                }

                ImGui.PopID();
            }
        }

        private static void CenterText(string text)
        {
            float columnWidth = ImGui.GetColumnWidth(); 
            float textWidth = ImGui.CalcTextSize(text).X;

            float rowHeight = ImGui.GetTextLineHeightWithSpacing(); 
            float textHeight = ImGui.CalcTextSize(text).Y;

            float cursorX = ImGui.GetCursorPosX() + (columnWidth - textWidth) * 0.5f;
            float cursorY = ImGui.GetCursorPosY() + (rowHeight - textHeight) * 0.5f;

            cursorX = Math.Max(cursorX, ImGui.GetCursorPosX()); 
            cursorY = Math.Max(cursorY, ImGui.GetCursorPosY());

            ImGui.SetCursorPos(new Vector2(cursorX, cursorY));
            ImGui.Text(text);
        }

        private static void CenterTextInHeight(string text)
        {
            float rowHeight = ImGui.GetTextLineHeightWithSpacing(); 
            float textHeight = ImGui.CalcTextSize(text).Y;

            float cursorY = ImGui.GetCursorPosY() + (rowHeight - textHeight) * 0.5f;
            cursorY = Math.Max(cursorY, ImGui.GetCursorPosY()); 

            ImGui.SetCursorPosY(cursorY);
            ImGui.Text(text);
        }

        // Draw filtered worklist rows for the table
        private static void DrawFilteredWorklistTableRows(WorkListUi currentInstance, float textLineHeight, bool usingIceTheme)
        {
            var filteredList = currentInstance.GetFilteredWorklists();

            for (int i = 0; i < filteredList.Count; i++)
            {
                var worklist = filteredList[i];
                int originalIndex = currentInstance.savedWorklists.IndexOf(worklist);

                ImGui.TableNextRow();

                ImGui.TableSetColumnIndex(0);
                bool isSelected = currentInstance.selectedWorklistIndex == originalIndex;

                if (isSelected && usingIceTheme)
                {
                    int headerSelectStyleCount = ThemeHelper.PushHeaderStyle();
                    if (ImGui.Selectable($"{worklist.Name}###wl{originalIndex}", isSelected))
                    {
                        currentInstance.selectedWorklistIndex = originalIndex;
                    }
                    ImGui.PopStyleColor(headerSelectStyleCount);
                }
                else
                {
                    if (ImGui.Selectable($"{worklist.Name}###wl{originalIndex}", isSelected))
                    {
                        currentInstance.selectedWorklistIndex = originalIndex;
                    }
                }

                ImGui.TableSetColumnIndex(1);
                ImGui.Text(worklist.CreatedAt.ToString("yyyy-MM-dd HH:mm"));

                ImGui.TableSetColumnIndex(2);
                ImGui.PushID(originalIndex);

                float columnWidth = ImGui.GetColumnWidth();
                float buttonSpacing = 8f.Scale();
                float buttonWidth = (columnWidth - buttonSpacing) / 2 - 4;
                
                float minButtonWidth = Math.Max(60, ImGui.CalcTextSize("Import".Loc()).X + 16);
                buttonWidth = Math.Max(buttonWidth, minButtonWidth);

                if (usingIceTheme)
                {
                    int btnImportStyleCount = ThemeHelper.PushButtonStyle();
                    ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.15f, 0.5f, 0.7f, 0.8f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.25f, 0.6f, 0.8f, 0.9f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.3f, 0.7f, 0.9f, 1.0f));

                    if (ImGui.Button("Import".Loc(), new Vector2(buttonWidth, textLineHeight * 1.2f)))
                    {
                        currentInstance.selectedWorklistIndex = originalIndex;
                        currentInstance.ImportWorklist(worklist);
                    }

                    ImGui.PopStyleColor(3);
                    ImGui.PopStyleVar();
                    ImGui.PopStyleColor(btnImportStyleCount);

                    ImGui.SameLine(0, buttonSpacing);

                    ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.7f, 0.1f, 0.1f, 0.8f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.8f, 0.2f, 0.2f, 0.9f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.9f, 0.3f, 0.3f, 1.0f));

                    if (ImGui.Button("Delete".Loc(), new Vector2(buttonWidth, textLineHeight * 1.2f)))
                    {
                        currentInstance.DeleteWorklist(originalIndex);
                    }

                    ImGui.PopStyleColor(3);
                    ImGui.PopStyleVar();
                }
                else
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.15f, 0.5f, 0.7f, 0.8f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.25f, 0.6f, 0.8f, 0.9f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.3f, 0.7f, 0.9f, 1.0f));

                    if (ImGui.Button("Import".Loc(), new Vector2(buttonWidth, textLineHeight * 1.2f)))
                    {
                        currentInstance.selectedWorklistIndex = originalIndex;
                        currentInstance.ImportWorklist(worklist);
                    }

                    ImGui.PopStyleColor(3);

                    ImGui.SameLine(0, buttonSpacing);

                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.7f, 0.1f, 0.1f, 0.8f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.8f, 0.2f, 0.2f, 0.9f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.9f, 0.3f, 0.3f, 1.0f));

                    if (ImGui.Button("Delete".Loc(), new Vector2(buttonWidth, textLineHeight * 1.2f)))
                    {
                        currentInstance.DeleteWorklist(originalIndex);
                    }

                    ImGui.PopStyleColor(3);
                }

                ImGui.PopID();
            }
        }

        // Helper method to draw the Save Worklist tab content
        private static void DrawSaveWorklistSection(WorkListUi currentInstance, float textLineHeight, bool usingIceTheme)
        {
            if (usingIceTheme)
            {
                int textStyleCount = ThemeHelper.PushHeadingTextStyle();
                if (currentInstance._isNewList)
                {
                    ImGui.Text("Active Worklist".Loc());
                }
                else
                {
                    ImGui.Text("Edit Current Worklist".Loc());
                }
                ImGui.PopStyleColor(textStyleCount);
            }
            else
            {
                if (currentInstance._isNewList)
                {
                    ImGui.Text("Active Worklist".Loc());
                }
                else
                {
                    ImGui.Text("Edit Current Worklist".Loc());
                }
            }
            
            ImGui.Separator();
            ImGui.Spacing();
            
            // Add indicator for current loaded worklist
            if (!currentInstance._isNewList && !string.IsNullOrEmpty(currentInstance._currentWorklistFile))
            {
                ImGui.TextColored(new Vector4(0.9f, 0.7f, 0.2f, 1.0f), 
                    "Using worklist: ??".Loc(currentInstance.exportWorklistName));
                ImGui.Spacing();
            }
            
            ImGui.AlignTextToFramePadding();
            ImGui.Text("Worklist Name:".Loc());
            ImGui.SameLine();
            
            float inputWidth = ImGui.GetContentRegionAvail().X;
            if (!currentInstance._isNewList)
            {
                inputWidth -= 60; 
            }
            
            if (usingIceTheme)
            {
                int controlStyleCount = ThemeHelper.PushControlStyle();
                ImGui.SetNextItemWidth(inputWidth);
                ImGui.InputText("###WorklistNameInput", ref currentInstance.exportWorklistName, 50);
                ImGui.PopStyleColor(controlStyleCount);
            }
            else
            {
                ImGui.SetNextItemWidth(inputWidth);
                ImGui.InputText("###WorklistNameInput", ref currentInstance.exportWorklistName, 50);
            }
            
            // Add clear button for imported worklists
            if (!currentInstance._isNewList)
            {
                ImGui.SameLine();
                if (ImGui.Button("Clear".Loc(), new Vector2(50f.Scale(), 0)))
                {
                    currentInstance._isNewList = true;
                    currentInstance._currentWorklistFile = string.Empty;
                    currentInstance.exportWorklistName = string.Empty;
                }
                
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.Text("Clear current worklist and start a new one".Loc());
                    ImGui.EndTooltip();
                }
            }
            
            ImGui.Spacing();
            
            bool canExport = !string.IsNullOrWhiteSpace(currentInstance.exportWorklistName) && C.workList.Count > 0;
            string buttonLabel = currentInstance._isNewList ? "Save New Worklist".Loc() : "Save Changes".Loc();
            
            float buttonWidth = Math.Min(ImGui.GetContentRegionAvail().X * 0.7f, 250);
            float buttonHeight = textLineHeight * 1.2f;
            
            float availWidth = ImGui.GetContentRegionAvail().X;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (availWidth - buttonWidth) * 0.5f);
            
            if (usingIceTheme)
            {
                int btnExportStyleCount = ThemeHelper.PushButtonStyle();
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);
                
                using (ImRaii.Disabled(!canExport))
                {
                    if (ImGui.Button(buttonLabel, new Vector2(buttonWidth, buttonHeight)))
                    {
                        currentInstance.ExportWorklist(currentInstance.exportWorklistName);
                    }
                }
                
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(btnExportStyleCount);
            }
            else
            {
                using (ImRaii.Disabled(!canExport))
                {
                    if (ImGui.Button(buttonLabel, new Vector2(buttonWidth, buttonHeight)))
                    {
                        currentInstance.ExportWorklist(currentInstance.exportWorklistName);
                    }
                }
            }
            
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && !canExport)
            {
                ImGui.BeginTooltip();
                if (C.workList.Count == 0)
                {
                    ImGui.Text("Worklist is empty. Add items before saving.".Loc());
                }
                else
                {
                    ImGui.Text("Enter a name for the worklist to save".Loc());
                }
                ImGui.EndTooltip();
            }
            
            if (!currentInstance._isNewList)
            {
                ImGui.Spacing();
                ImGui.Spacing();
                
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (availWidth - buttonWidth) * 0.5f);
                
                if (usingIceTheme)
                {
                    int btnNewListStyleCount = ThemeHelper.PushButtonStyle();
                    ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);
                    
                    if (ImGui.Button("Create New List".Loc(), new Vector2(buttonWidth, buttonHeight)))
                    {
                        currentInstance._isNewList = true;
                        currentInstance._currentWorklistFile = string.Empty;
                        currentInstance.exportWorklistName = string.Empty;
                    }
                    
                    ImGui.PopStyleVar();
                    ImGui.PopStyleColor(btnNewListStyleCount);
                }
                else
                {
                    if (ImGui.Button("Create New List".Loc(), new Vector2(buttonWidth, buttonHeight)))
                    {
                        currentInstance._isNewList = true;
                        currentInstance._currentWorklistFile = string.Empty;
                        currentInstance.exportWorklistName = string.Empty;
                    }
                }
            }
        }
        
        // Helper method to draw the Import tab content
        private static void DrawImportSection(WorkListUi currentInstance, float textLineHeight, bool usingIceTheme)
        {
            if (usingIceTheme)
            {
                int textStyleCount = ThemeHelper.PushHeadingTextStyle();
                ImGui.Text("Import Worklist from Clipboard".Loc());
                ImGui.PopStyleColor(textStyleCount);
            }
            else
            {
                ImGui.Text("Import Worklist from Clipboard".Loc());
            }
            
            ImGui.Separator();
            ImGui.Spacing();
            
            ImGui.TextWrapped("Copy a worklist in JSON format to your clipboard, then click the button below to import it.".Loc());
            ImGui.Spacing();
            
            float buttonWidth = Math.Min(ImGui.GetContentRegionAvail().X * 0.7f, 250);
            float buttonHeight = textLineHeight * 1.2f;
            
            float availWidth = ImGui.GetContentRegionAvail().X;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (availWidth - buttonWidth) * 0.5f);
            
            if (usingIceTheme)
            {
                int btnClipboardStyleCount = ThemeHelper.PushButtonStyle();
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);
                
                if (ImGui.Button("Import from Clipboard".Loc(), new Vector2(buttonWidth, buttonHeight)))
                {
                    currentInstance.ImportFromClipboard();
                }
                
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(btnClipboardStyleCount);
            }
            else
            {
                if (ImGui.Button("Import from Clipboard".Loc(), new Vector2(buttonWidth, buttonHeight)))
                {
                    currentInstance.ImportFromClipboard();
                }
            }
            
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.Text("Import a worklist from clipboard in JSON format".Loc());
                ImGui.EndTooltip();
            }
            
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            
            if (usingIceTheme)
            {
                int textStyleCount = ThemeHelper.PushHeadingTextStyle();
                ImGui.Text("Export Current Worklist to Clipboard".Loc());
                ImGui.PopStyleColor(textStyleCount);
            }
            else
            {
                ImGui.Text("Export Current Worklist to Clipboard".Loc());
            }
            
            ImGui.Spacing();
            
            bool hasItems = C.workList.Count > 0;
            
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (availWidth - buttonWidth) * 0.5f);
            
            using (ImRaii.Disabled(!hasItems))
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.15f, 0.5f, 0.7f, hasItems ? 0.8f : 0.4f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.25f, 0.6f, 0.8f, 0.9f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.3f, 0.7f, 0.9f, 1.0f));
                
                if (ImGui.Button("Copy Worklist as JSON".Loc(), new Vector2(buttonWidth, buttonHeight)))
                {
                    if (hasItems)
                    {
                        currentInstance.CopyWorklistAsJson();
                    }
                }
                
                ImGui.PopStyleColor(3);
            }
            
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.BeginTooltip();
                if (hasItems)
                {
                    ImGui.Text("Copy as formatted JSON for sharing with others".Loc());
                }
                else
                {
                    ImGui.Text("Add items to your worklist first".Loc());
                }
                ImGui.EndTooltip();
            }
        }
        
        // Helper method to draw the Saved Worklists tab content
        private static void DrawSavedWorklistsSection(WorkListUi currentInstance, float textLineHeight, bool usingIceTheme)
        {
            if (usingIceTheme)
            {
                int textStyleCount = ThemeHelper.PushHeadingTextStyle();
                ImGui.Text("Saved Worklists".Loc());
                ImGui.PopStyleColor(textStyleCount);
            }
            else
            {
                ImGui.Text("Saved Worklists".Loc());
            }
            
            float folderButtonWidth = ImGui.CalcTextSize("Open Folder".Loc()).X + 20;
            ImGui.SameLine(ImGui.GetContentRegionAvail().X - folderButtonWidth);
            
            if (usingIceTheme)
            {
                int btnFolderStyleCount = ThemeHelper.PushButtonStyle();
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);
                
                if (ImGui.Button("Open Folder".Loc(), new Vector2(folderButtonWidth, 0)))
                {
                    currentInstance.OpenWorklistFolder();
                }
                
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(btnFolderStyleCount);
            }
            else
            {
                if (ImGui.Button("Open Folder".Loc(), new Vector2(folderButtonWidth, 0)))
                {
                    currentInstance.OpenWorklistFolder();
                }
            }
            
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.Text("Open the worklists folder in file explorer".Loc());
                ImGui.EndTooltip();
            }
            
            ImGui.Separator();
            ImGui.Spacing();
            
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Search:".Loc());
            ImGui.SameLine();
            
            if (usingIceTheme)
            {
                int controlStyleCount = ThemeHelper.PushControlStyle();
                ImGui.SetNextItemWidth(-1);
                ImGui.InputText("###WorklistSearchInput", ref currentInstance._worklistSearchFilter, 50);
                ImGui.PopStyleColor(controlStyleCount);
            }
            else
            {
                ImGui.SetNextItemWidth(-1);
                ImGui.InputText("###WorklistSearchInput", ref currentInstance._worklistSearchFilter, 50);
            }
            
            ImGui.Spacing();
            
            int totalLists = currentInstance.savedWorklists.Count;
            int visibleLists = currentInstance.GetFilteredWorklists().Count;
            
            if (currentInstance.savedWorklists.Count == 0)
            {
                ImGui.Spacing();
                ImGui.TextDisabled("No saved worklists found".Loc());
            }
            else
            {
                ImGui.TextDisabled("Showing ?? of ?? worklists".Loc(visibleLists, totalLists));
                ImGui.Spacing();
                
                float remainingSpace = ImGui.GetContentRegionAvail().Y * 0.95f;
                
                if (usingIceTheme)
                {
                    ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, ThemeHelper.DeepIceBlue);
                    int headerStyleCount = ThemeHelper.PushHeaderStyle();
                    
                    // 帶 ScrollY 的表整塊不在可見範圍時 BeginTable 回 false：推彈不可只放在 true 分支裡。
                    var savedTableOpen = ImGui.BeginTable("###SavedWorklistsTable", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY);
                    if (savedTableOpen)
                    {
                        float nameColWidth = Math.Max(140, textLineHeight * 10);
                        float dateColWidth = Math.Max(120, textLineHeight * 7);
                        float actionColWidth = Math.Max(170, textLineHeight * 10);
                        
                        ImGui.TableSetupColumn("Name".Loc() + "###WorklistName", ImGuiTableColumnFlags.WidthFixed, nameColWidth);
                        ImGui.TableSetupColumn("Created".Loc() + "###WorklistCreated", ImGuiTableColumnFlags.WidthFixed, dateColWidth);
                        ImGui.TableSetupColumn("Actions".Loc() + "###WorklistActions", ImGuiTableColumnFlags.WidthFixed, actionColWidth);
                        
                        ImGui.TableHeadersRow();
                    }

                    ImGui.PopStyleColor(headerStyleCount + 1);

                    if (savedTableOpen)
                    {
                        DrawFilteredWorklistTableRows(currentInstance, textLineHeight, usingIceTheme);
                        
                        ImGui.EndTable();
                    }
                }
                else
                {
                    if (ImGui.BeginTable("###SavedWorklistsTable", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY))
                    {
                        float nameColWidth = Math.Max(140, textLineHeight * 10);
                        float dateColWidth = Math.Max(120, textLineHeight * 7);
                        float actionColWidth = Math.Max(170, textLineHeight * 10);
                        
                        ImGui.TableSetupColumn("Name".Loc() + "###WorklistName", ImGuiTableColumnFlags.WidthFixed, nameColWidth);
                        ImGui.TableSetupColumn("Created".Loc() + "###WorklistCreated", ImGuiTableColumnFlags.WidthFixed, dateColWidth);
                        ImGui.TableSetupColumn("Actions".Loc() + "###WorklistActions", ImGuiTableColumnFlags.WidthFixed, actionColWidth);
                        
                        ImGui.TableHeadersRow();
                        
                        DrawFilteredWorklistTableRows(currentInstance, textLineHeight, usingIceTheme);
                        
                        ImGui.EndTable();
                    }
                }
            }
        }

        #endregion
    }
}
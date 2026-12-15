using ChilledLeves.Utilities;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TcUiKit;

namespace ChilledLeves.Ui
{
    internal class AlertSettings : Window
    {
        public AlertSettings() : base($"{"Chilled Leves Alert Settings".Loc()} ###ChilledLevesAlertSettings")
        {
            Flags = ImGuiWindowFlags.None;

            P.windowSystem.AddWindow(this);
        }

        public void Dispose()
        {
            P.windowSystem.RemoveWindow(this);
        }

        bool blacklist = C.blacklistFeature;
        bool whitelist = C.whitelistFeature;

        public override void PreDraw()
        {
            base.PreDraw();
            // Window 套用 SizeConstraints 時會再乘 GlobalScale，這裡先除掉，只留字級比。
            SizeConstraints = new()
            {
                MinimumSize = new Vector2(300, 300).Scale() / ImGuiHelpers.GlobalScale,
                MaximumSize = new Vector2(2000, 2000).Scale() / ImGuiHelpers.GlobalScale,
            };
        }

        public override void Draw()
        {
            if (blacklist && whitelist)
            {
                whitelist = true;
                blacklist = false;

                C.whitelistFeature = whitelist;
                C.blacklistFeature = blacklist;
                C.Save();
            }

            if (ImGui.RadioButton("Blacklist".Loc(), blacklist))
            {
                whitelist = false;
                C.whitelistFeature = whitelist;

                blacklist = true;
                C.blacklistFeature = blacklist;
                C.Save();
            }
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            if (TcUi.InfoMarker(sameLine: false))
            {
                using var tip = TcUi.BeginTooltip();
                ImGui.Text("Will have it alert for all characters except the ones in the blacklist".Loc());
            }

            if (ImGui.RadioButton("Whitelist".Loc(), whitelist))
            {
                whitelist = true;
                C.whitelistFeature = whitelist;

                blacklist = false;
                C.blacklistFeature = blacklist;
                C.Save();
            }
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            if (TcUi.InfoMarker(sameLine: false))
            {
                using var tip = TcUi.BeginTooltip();
                ImGui.Text("Will ONLY alert for the characters in the whitelist".Loc());
            }

            NotificationAlerts();

            string list = "";
            if (blacklist)
                list = "blacklist";
            else if (whitelist)
                list = "whitelist";

            if (ImGui.Button("Add character to ??".Loc(list.Loc()) + "###AddCharacterToList"))
            {
                var character = Svc.Objects.LocalPlayer.Name.ToString();
                var id = Svc.PlayerState.ContentId;

                if (whitelist && !C.whitelistCharacters.ContainsKey(id))
                    C.whitelistCharacters.Add(id, character);

                if (blacklist && !C.blacklistCharacters.ContainsKey(id))
                    C.blacklistCharacters.Add(id, character);

                C.Save();
            }

            if (ImGui.BeginChild("###ChildAlertChild", ImGui.GetContentRegionAvail(), true))
            {
                if (whitelist)
                {
                    foreach (var character in C.whitelistCharacters)
                    {
                        ImGui.AlignTextToFramePadding();
                        ImGui.Text($"{character.Value}");
                        ImGui.SameLine();
                        ImGui.PushFont(UiBuilder.IconFont);
                        if (ImGui.Button(FontAwesome.Trash + $"###WL_{character.Value}"))
                        {
                            C.whitelistCharacters.Remove(character);
                            C.Save();
                        }
                        ImGui.PopFont();
                    }
                }

                if (blacklist)
                {
                    foreach (var character in C.blacklistCharacters)
                    {
                        ImGui.AlignTextToFramePadding();
                        ImGui.Text($"{character.Value}");
                        ImGui.SameLine();
                        ImGui.PushFont(UiBuilder.IconFont);
                        if (ImGui.Button(FontAwesome.Trash + $"###BL_{character.Value}"))
                        {
                            C.blacklistCharacters.Remove(character);
                            C.Save();
                        }
                        ImGui.PopFont();
                    }
                }

                ImGui.EndChild();
            }
        }

        private Sounds selectedSound = C.Sounds;
        private bool PlaySound = C.PlaySound;
        private bool ShowWindow = C.ShowOverlayAlert;
        private readonly Sounds[] soundValues = Enum.GetValues(typeof(Sounds)).Cast<Sounds>().ToArray();
        private readonly string[] soundNames = Enum.GetValues(typeof(Sounds)).Cast<Sounds>().Select(s => s.ToName().Loc()).ToArray();

        private bool SendChat = C.SendChat;
        private int LeveNotificationAmount = C.LeveAlertAmount;

        private void NotificationAlerts()
        {
            int currentIndex = Array.IndexOf(soundValues, selectedSound);
            if (ImGui.Checkbox("###ShowSoundEffect", ref PlaySound))
            {
                if (C.PlaySound != PlaySound)
                {
                    C.PlaySound = PlaySound;
                    C.Save();
                }
            }
            ImGui.AlignTextToFramePadding();
            ImGui.SameLine();
            ImGui.Text("Sound Effect".Loc());
            if (PlaySound)
            {
                ImGui.SameLine();
                if (ImGui.Combo("###Select Sound_LeveSE", ref currentIndex, soundNames, soundNames.Length))
                {
                    selectedSound = soundValues[currentIndex]; // Update your selected sound
                    C.Sounds = selectedSound; // Set the variable in C
                    UIGlobals.PlaySoundEffect((uint)selectedSound);
                    C.Save();
                }
            }

            ImGui.Spacing();

            if (ImGui.Checkbox("###ChatMessage", ref SendChat))
            {
                if (C.SendChat != SendChat)
                {
                    C.SendChat = SendChat;
                    C.Save();
                }
            }
            ImGui.SameLine();
            ImGui.Text("Chat Notification".Loc());

            if (ImGui.Checkbox("###ShowAlertWindow", ref ShowWindow))
            {
                if (C.ShowOverlayAlert != ShowWindow)
                {
                    C.ShowOverlayAlert = ShowWindow;
                    C.Save();
                }
            }
            ImGui.SameLine();
            ImGui.Text("Show Alert Window".Loc());

            ImGui.Spacing();

            ImGui.Text("Leve Notification Amount".Loc());
            ImGui.SameLine();
            if (TcUi.InfoMarker(sameLine: false))
            {
                using var tip = TcUi.BeginTooltip();
                ImGui.Text("Amount that you want the notification to go off on.".Loc());
                ImGui.Text("Will alert you when your current leves is at or above this amount.".Loc());
            }
            if (ImGui.SliderInt("###LeveAmount", ref LeveNotificationAmount, 1, 100))
            {
                if (C.LeveAlertAmount != LeveNotificationAmount)
                {
                    C.LeveAlertAmount = LeveNotificationAmount;
                    C.Save();
                }
            }
        }
    }
}

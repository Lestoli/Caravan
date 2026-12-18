using System.Linq;
using System.Numerics;
using Caravan.Game;
using Caravan.Net;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;

namespace Caravan.Windows;

public sealed class MainWindow : Window
{
    private static readonly Vector4 Green = new(0.4f, 1f, 0.4f, 1f);
    private static readonly Vector4 Red = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Yellow = new(1f, 0.85f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.65f, 0.7f, 0.8f, 1f);

    private readonly Plugin plugin;
    private Configuration Config => plugin.Config;

    public MainWindow(Plugin plugin) : base("Caravan###CaravanMain")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(620, 320), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
        Size = new Vector2(860, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        var b = plugin.Brain;

        if(b.Running)
        {
            if(ImGui.Button("Stop everyone", new Vector2(150, 30))) b.SetRunning(false);
        }
        else if(ImGui.Button("Start everyone", new Vector2(150, 30))) b.SetRunning(true);
        ImGui.SameLine();
        ImGui.TextColored(b.Running ? Green : Dim, b.Running ? "Running" : "Stopped");
        ImGui.SameLine();
        ImGui.TextColored(Dim, $"   {b.LinkState}   {1 + b.Others.Count} character(s) linked   This one is {(b.IsLeader ? "the LEADER" : "a follower")}");

        var behind = b.Others.Values.Where(m => m.Ver != Caravan.Group.Brain.Version).Select(m => $"{m.Name} ({(m.Ver.Length > 0 ? m.Ver : "older")})").ToList();
        if(behind.Count > 0)
            ImGui.TextWrapped($"Not on the same Caravan version as this client ({Caravan.Group.Brain.Version}): {string.Join(", ", behind)}. Update Caravan on those clients (/xlplugins), or they will ignore newer options.");
        else ImGui.TextColored(Dim, $"Caravan {Caravan.Group.Brain.Version} on every linked client");

        if(!b.NavInstalled) ImGui.TextColored(Red, "vnavmesh is not installed or not enabled on this client. Caravan needs it to walk.");
        else if(!b.NavReady) ImGui.TextColored(Yellow, "vnavmesh is still building the map for this zone.");

        var order = b.Order;
        ImGui.TextColored(Dim, "Group objective:");
        ImGui.SameLine();
        ImGui.TextUnformatted(order.Rally?.ToString() ?? "none yet");
        if(order.Hold) ImGui.TextColored(Yellow, "Leader is holding: " + order.Note);

        if(ImGui.Button("Write problem report")) b.WriteReports();
        if(ImGui.IsItemHovered()) ImGui.SetTooltip("Every client saves what it sees right now to " + b.ReportFolder);
        if(!b.IsLeader) { ImGui.SameLine(); if(ImGui.Button("Make this character the leader")) b.SetLeader(b.Me.Cid); }
        if(Config.FullAccounts.Count == 0) ImGui.TextColored(Yellow, "Tick \"Full\" for the characters on paid accounts: they send the party invites (two are needed to split for dungeons).");

        ImGui.Separator();
        if(ImGui.BeginTable("##roster", 8, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Resizable))
        {
            ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthFixed, 150);
            ImGui.TableSetupColumn("Full", ImGuiTableColumnFlags.WidthFixed, 30);
            ImGui.TableSetupColumn("Job", ImGuiTableColumnFlags.WidthFixed, 60);
            ImGui.TableSetupColumn("HP", ImGuiTableColumnFlags.WidthFixed, 45);
            ImGui.TableSetupColumn("Zone", ImGuiTableColumnFlags.WidthFixed, 130);
            ImGui.TableSetupColumn("Doing", ImGuiTableColumnFlags.WidthStretch, 2);
            ImGui.TableSetupColumn("Own quest step", ImGuiTableColumnFlags.WidthStretch, 2);
            ImGui.TableSetupColumn("Window", ImGuiTableColumnFlags.WidthFixed, 130);
            ImGui.TableHeadersRow();
            var leader = b.LeaderCid;
            foreach(var m in b.Everyone.ToList())
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextColored(m.Cid == leader ? Green : Vector4.One, (m.Cid == leader ? "★ " : "") + m.Name);
                ImGui.TableNextColumn();
                var full = Config.FullAccounts.Contains(m.Cid);
                if(ImGui.Checkbox($"##full{m.Cid}", ref full)) b.SetFullAccount(m.Cid, full);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{JobName(m.Job)} {m.Level}");
                ImGui.TableNextColumn();
                ImGui.TextColored(m.Dead ? Red : m.HpPct < Config.RestHpPercent ? Yellow : Vector4.One, m.Dead ? "down" : $"{m.HpPct:F0}%");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(m.Inst != 0 ? $"{ZoneName(m.Zone)} ({m.Inst})" : ZoneName(m.Zone));
                ImGui.TableNextColumn();
                var status = m == b.Me ? b.Status : m.Status;
                ImGui.TextColored(status.StartsWith("STUCK") || status.StartsWith("Error") ? Red : Vector4.One, status);
                ImGui.TableNextColumn();
                var objective = m.Obj == null ? "-" : $"{(m.Obj.Kind == 0 ? "Accept" : m.Obj.Kind == 2 ? "Duty" : "Step " + m.Obj.Seq)}: {m.Obj.Name}";
                ImGui.TextUnformatted(objective);
                ImGui.TableNextColumn();
                if(ImGui.SmallButton($"Show##{m.Cid}")) b.FocusClient(m);
                ImGui.SameLine();
                if(m.Cid == b.MainCid) ImGui.TextColored(Green, "main");
                else if(ImGui.SmallButton($"Main##{m.Cid}")) b.SetMainWindow(m.Cid);
                if(Config.HideUi)
                {
                    ImGui.SameLine();
                    if(ImGui.SmallButton($"UI##{m.Cid}")) b.ToggleInterface(m);
                    if(ImGui.IsItemHovered()) ImGui.SetTooltip("Show this character's game interface, or hide it again.");
                }
            }
            ImGui.EndTable();
        }
        if(QuestInfo.Problem.Length > 0) ImGui.TextColored(Yellow, "This character: " + QuestInfo.Problem);

        if(ImGui.CollapsingHeader("Windows"))
        {
            var save = false;
            ImGui.SetNextItemWidth(380);
            save |= ImGui.Combo("Layout", ref Config.Layout, Screens.Layouts, Screens.Layouts.Length);
            var monitors = Screens.Monitors(false);
            var names = monitors.Select((r, i) => $"Monitor {i + 1}: {r.W}x{r.H}").ToArray();
            if(names.Length > 0)
            {
                Config.LayoutMonitor = System.Math.Clamp(Config.LayoutMonitor, 0, names.Length - 1);
                ImGui.SetNextItemWidth(380);
                save |= ImGui.Combo("Main monitor", ref Config.LayoutMonitor, names, names.Length);
            }
            save |= ImGui.Checkbox("Borderless (no title bars, windows meet edge to edge)", ref Config.Borderless);
            save |= ImGui.Checkbox("Keep the taskbar visible", ref Config.KeepTaskbar);
            save |= ImGui.Checkbox("Mute every client except the main one", ref Config.MuteOthers);
            save |= ImGui.Checkbox("Put the character's name in the window title", ref Config.NameWindows);
            save |= ImGui.Checkbox("Take the slot again after a restart, and make room when another client starts", ref Config.AutoArrange);
            if(save) Config.Save();
            if(ImGui.Button("Arrange all windows", new Vector2(180, 26))) b.ArrangeWindows();
            ImGui.SameLine();
            if(ImGui.Button("Minimise all but the main window", new Vector2(250, 26))) b.MinimiseOthers();
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("Sends every other client to the taskbar. \"Arrange all windows\" brings them back; \"Show\" brings one back.");
            if(Screens.NotWindowed) ImGui.TextColored(Red, "This client is not in Windowed mode (System Configuration > Display Settings > Screen Mode), so its window cannot be resized.");
            if(Screens.Problem.Length > 0) ImGui.TextColored(Yellow, "This client's window did not fit its slot: " + Screens.Problem);
            ImGui.TextColored(Dim, "The game must be in Windowed mode. \"Main\" in the list swaps which client gets the big window; \"Show\" brings a client to the front.");
        }

        if(ImGui.CollapsingHeader("Performance"))
        {
            ImGui.TextWrapped("For running many clients at once. These slow down every client except the main one, which keeps its full speed and its own graphics. The window you are clicking in is never slowed. The two buttons below apply straight away; the options under them apply when you press \"Apply to all clients\".");
            if(ImGui.Button("Best performance", new Vector2(160, 26)))
            {
                Config.OthersFps = 20;
                Config.MainFps = 60;
                Config.LowGraphics = true;
                Config.LowPriority = false;
                Config.HideUi = true;
                Config.Save();
                b.SetPerformance();
            }
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("20 fps and lowest graphics on the other clients, 60 fps on the main one, and a hidden interface, applied straight away.");
            ImGui.SameLine();
            if(ImGui.Button("Everything off", new Vector2(140, 26)))
            {
                Config.OthersFps = 0;
                Config.MainFps = 0;
                Config.LowGraphics = false;
                Config.FewObjects = false;
                Config.LowPriority = false;
                Config.PinCores = false;
                Config.HideUi = false;
                Config.Save();
                b.SetPerformance();
            }
            ImGui.SetNextItemWidth(200);
            ImGui.SliderInt("Frame rate cap for the other clients (0 = no cap)", ref Config.OthersFps, 0, 60);
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("Characters only think once per frame, so below about 15 they react and walk noticeably worse.");
            ImGui.SetNextItemWidth(200);
            ImGui.SliderInt("Frame rate cap for the main client (0 = no cap)", ref Config.MainFps, 0, 144);
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("With no cap the main client takes as much of the graphics card as it can, which leaves the other clients stuttering.");
            ImGui.Checkbox("Lowest graphics on the other clients (3D resolution, shadows, effects)", ref Config.LowGraphics);
            ImGui.Checkbox("Hide the game interface and chat: everything on the other clients, all but the quest list and Main Scenario guide on the main one", ref Config.HideUi);
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("\"UI\" in the character list shows one character's interface, and hides it again.\nA character that is waiting for you to click something shows everything until that is done.\nCaravan's own window stays on the main client.");
            ImGui.Checkbox("Draw the fewest characters on the other clients", ref Config.FewObjects);
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("Sets Character and Object Quantity to its minimum. In a crowded city this can hide people and NPCs, so leave it off if characters stop finding their quest NPCs.");
            ImGui.Checkbox("Below-normal processor priority for the other clients", ref Config.LowPriority);
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("Only for a PC with power to spare. On a PC that is already at its limit the other clients get almost no time at all and freeze.");
            ImGui.Checkbox("Give each of the other clients its own processor cores", ref Config.PinCores);
            if(Config.PinCores)
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(120);
                ImGui.SliderInt("cores each", ref Config.CoresEach, 1, 8);
            }
            if(ImGui.Button("Apply to all clients", new Vector2(180, 26))) { Config.Save(); b.SetPerformance(); }
            ImGui.SameLine();
            if(ImGui.Button("Keep this client's graphics as they are now")) b.RememberGraphics();
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("Press this on the main client after changing its graphics settings by hand. Otherwise Caravan puts back the settings it remembered from before.");
            ImGui.TextColored(Dim, "The frame caps and lowest graphics give most of the saving. Rendering cannot be switched off completely.");
        }

        if(ImGui.CollapsingHeader("Rotations"))
        {
            var r = b.Rotations;
            ImGui.TextWrapped("Each job is played from a priority list. To set your own, export the built-in lists, edit the job's text file, and reload. A file in the folder replaces the built-in list for that job.");
            if(ImGui.Button("Export built-in lists for editing")) r.ExportDefaults();
            ImGui.SameLine();
            if(ImGui.Button("Reload")) r.Reload();
            ImGui.TextColored(Dim, r.Folder);
            if(r.LastUsed.Length > 0) ImGui.TextColored(Dim, "Last button on this character: " + r.LastUsed);
            foreach(var e in r.Errors.Distinct().Take(12).ToList()) ImGui.TextColored(Red, e);
        }

        if(ImGui.CollapsingHeader("Settings (per client)"))
        {
            var save = false;
            ImGui.SetNextItemWidth(160);
            save |= ImGui.SliderFloat("Leader waits when someone is this far behind (yalms)", ref Config.StragglerDistance, 10f, 60f, "%.0f");
            ImGui.SetNextItemWidth(160);
            save |= ImGui.SliderInt("Rest until everyone is above this HP %", ref Config.RestHpPercent, 30, 100);
            ImGui.SetNextItemWidth(160);
            save |= ImGui.SliderFloat("Followers stay within (yalms)", ref Config.FollowDistance, 2f, 12f, "%.0f");
            save |= ImGui.Checkbox("Click through quest dialogue, accept and complete quests", ref Config.HandleDialogue);
            save |= ImGui.Checkbox("Skip cutscenes", ref Config.SkipCutscenes);
            save |= ImGui.Checkbox("Play my job with Caravan's rotations (turn off if another plugin fights for you)", ref Config.BuiltInCombat);
            save |= ImGui.Checkbox("Walk out of enemy area attacks", ref Config.DodgeAttacks);
            save |= ImGui.Checkbox("Teleport when the objective is in another zone and an aetheryte there is attuned", ref Config.UseTeleport);
            save |= ImGui.Checkbox("Accept party invites from the leader", ref Config.AutoJoinParty);
            save |= ImGui.Checkbox("Sprint on long walks", ref Config.Sprint);
            save |= ImGui.Checkbox("Ride a mount on long walks", ref Config.UseMount);
            save |= ImGui.Checkbox("Do class quests as they come up", ref Config.DoClassQuests);
            save |= ImGui.Checkbox("Form, split and re-join parties automatically", ref Config.ManageParty);
            save |= ImGui.Checkbox("Move to the main client's instance when a zone is split into instances", ref Config.SameInstance);
            save |= ImGui.Checkbox("Let more than two game clients run on this PC", ref Config.ManyClients);
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("The game refuses to start a third copy while two are running. With this on, each client gives up its place a few seconds after it starts, so the next one can open.");
            save |= ImGui.Checkbox("Queue for story dungeons and trials in parties of four", ref Config.DoDuties);
            save |= ImGui.Checkbox("Queue as Unrestricted Party (when a party is not 1 tank, 1 healer, 2 damage)", ref Config.UnrestrictedParty);
            ImGui.SetNextItemWidth(100);
            if(ImGui.InputInt("Link port (same on every client; reload the plugin after changing)", ref Config.Port, 0)) { Config.Port = System.Math.Clamp(Config.Port, 1024, 65535); save = true; }
            if(save) Config.Save();
        }
    }

    private static string JobName(uint job) =>
        Svc.Data.GetExcelSheet<ClassJob>().TryGetRow(job, out var row) ? row.Abbreviation.ExtractText() : "?";

    private static string ZoneName(uint zone) =>
        Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(zone, out var row) ? row.PlaceName.ValueNullable?.Name.ExtractText() ?? zone.ToString() : zone.ToString();
}

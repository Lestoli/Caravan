using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using ECommons.Interop;
using ECommons.Throttlers;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Caravan.Game;

/// <summary>Clicks through the windows a quest puts in the way: talk boxes, accept / complete, hand-ins, yes-no prompts, duty pops.</summary>
public static unsafe class Dialogs
{
    /// <summary>Copy of this zone to move to at the aetheryte (1-9). 0 = not changing instance.</summary>
    public static int WantInstance;
    private static string travelLine = "";
    /// <summary>The aetheryte menu's "Travel to Instanced Area." line, in the game's own language.</summary>
    private static string TravelLine
    {
        get
        {
            if(travelLine.Length > 0) return travelLine;
            try { travelLine = Svc.Data.GetExcelSheet<ECommons.ExcelServices.Sheets.QuestDialogueText>(name: "transport/Aetheryte").GetRow(16).Value.GetText().Trim(); }
            catch { }
            if(travelLine.Length == 0) travelLine = "Travel to Instanced Area";
            return travelLine;
        }
    }

    /// <summary>The last menu an NPC offered and the line that was taken, for the status line and the problem report.</summary>
    public static string LastMenu = "";
    // How many times each menu (told apart by its lines) has been answered lately, so the same line is not taken for ever.
    private static readonly Dictionary<string, int> answered = new();
    private static long answeredTick;
    private static string menuProblem = "";
    private static long menuProblemUntil;

    /// <summary>
    /// Which line to take when none is named after the quest: the first one, but if the same menu keeps coming
    /// back, the next line each time, so every line gets its turn instead of the first being pressed for ever.
    /// Once every line has had a turn and the menu is still coming back, that is reported as a problem.
    /// </summary>
    private static int NextLine(List<string> lines)
    {
        var now = Environment.TickCount64;
        if(now - answeredTick > 90000) answered.Clear();   // a while since the last menu: start afresh
        answeredTick = now;
        var key = string.Join(" | ", lines);
        var turn = answered.GetValueOrDefault(key);
        answered[key] = turn + 1;
        if(turn >= lines.Count)
        {
            // Kept up for a little while so the status does not flicker between this and "Talking".
            menuProblem = $"this menu keeps coming back whatever is picked: {key}";
            menuProblemUntil = now + 15000;
            Problem = menuProblem;
        }
        return turn % lines.Count;
    }

    private static long deadSince;
    private static long resultSince;
    private static int requestSlot;

    /// <summary>Set while a window needs something this plugin cannot do by itself.</summary>
    public static string Problem = "";
    /// <summary>Until this tick, say yes to the "leave party?" prompt we caused ourselves.</summary>
    public static long ConfirmLeaveUntil;

    public static bool InCutscene =>
        Svc.Condition[ConditionFlag.WatchingCutscene] || Svc.Condition[ConditionFlag.WatchingCutscene78] || Svc.Condition[ConditionFlag.OccupiedInCutSceneEvent];

    private static bool InEvent =>
        Svc.Condition[ConditionFlag.OccupiedInQuestEvent] || Svc.Condition[ConditionFlag.OccupiedInEvent] || Svc.Condition[ConditionFlag.Occupied] || Svc.Condition[ConditionFlag.Occupied33];

    /// <param name="questName">Used to pick the right line when an NPC offers several.</param>
    /// <param name="inviterName">Whose party invites to accept ("" = nobody's).</param>
    /// <param name="travelHint">Name of the zone we are trying to reach, to pick the right destination from a ferry or airship menu.</param>
    public static void Tick(Configuration config, string questName, string inviterName, string travelHint)
    {
        var now = Environment.TickCount64;
        Problem = now < menuProblemUntil ? menuProblem : "";
        var dead = Svc.Condition[ConditionFlag.Unconscious];
        if(!dead) deadSince = 0;
        else if(deadSince == 0) deadSince = now;

        // Party invite from our group's inviter.
        if(config.AutoJoinParty && inviterName.Length > 0)
        {
            var invite = InfoProxyPartyInvite.Instance();
            if(invite != null && invite->InviteTime != 0 && invite->InviterName.ToString() == inviterName && EzThrottler.Throttle("Caravan.Join", 3000))
                Chat.ExecuteCommand("/join");
        }

        // The aethernet list has no place in questing; if it is open (an aetheryte got used twice), close it.
        var town = (AtkUnitBase*)Svc.GameGui.GetAddonByName("TelepotTown", 1).Address;
        if(town != null && town->IsVisible)
        {
            if(EzThrottler.Throttle("Caravan.CloseTown", 700)) town->Close(true);
            return;
        }

        // Duty is ready.
        if(GenericHelpers.TryGetAddonMaster<AddonMaster.ContentsFinderConfirm>(out var pop) && pop.IsAddonReady)
        {
            if(config.DoDuties && EzThrottler.Throttle("Caravan.Commence", 1000)) pop.Commence();
            return;
        }

        if(GenericHelpers.TryGetAddonMaster<AddonMaster.SelectYesno>(out var yesno) && yesno.IsAddonReady)
        {
            // Dead: give a healer a few seconds to raise us; after that take whatever is offered (raise, or return).
            if(dead) { if(now - deadSince > 8000 && EzThrottler.Throttle("Caravan.Yes", 1000)) yesno.Yes(); }
            else if((InEvent || InCutscene || now < ConfirmLeaveUntil || (inviterName.Length > 0 && yesno.Text.Contains(inviterName))) && EzThrottler.Throttle("Caravan.Yes", 500)) yesno.Yes();
            return;
        }

        if(InCutscene && config.SkipCutscenes)
        {
            if(GenericHelpers.TryGetAddonMaster<AddonMaster.SelectString>(out var skip) && skip.IsAddonReady)
            {
                if(skip.EntryCount > 0 && EzThrottler.Throttle("Caravan.Skip", 500)) skip.Entries[0].Select();
            }
            else if(EzThrottler.Throttle("Caravan.Esc", 1500)) WindowsKeypress.SendKeypress(LimitedKeys.Escape);
            return;
        }

        if(GenericHelpers.TryGetAddonMaster<AddonMaster.Talk>(out var talk) && talk.IsAddonReady)
        {
            if(EzThrottler.Throttle("Caravan.Talk", 150)) talk.Click();
            return;
        }
        if(GenericHelpers.TryGetAddonMaster<AddonMaster.JournalAccept>(out var accept) && accept.IsAddonReady)
        {
            if(EzThrottler.Throttle("Caravan.Accept", 500)) accept.Accept();
            return;
        }
        if(GenericHelpers.TryGetAddonMaster<AddonMaster.JournalResult>(out var result) && result.IsAddonReady)
        {
            if(resultSince == 0) resultSince = now;
            if(result.Addon->CompleteButton != null && result.Addon->CompleteButton->IsEnabled)
            {
                if(EzThrottler.Throttle("Caravan.Complete", 500)) result.Complete();
            }
            else if(now - resultSince > 3000) Problem = "choose a quest reward on this character (click one, the rest is automatic)";
            return;
        }
        resultSince = 0;

        // Item hand-in: put the asked-for items in the slots one at a time, then hand over.
        if(GenericHelpers.TryGetAddonMaster<AddonMaster.Request>(out var request) && request.IsAddonReady)
        {
            var menu = (AtkUnitBase*)Svc.GameGui.GetAddonByName("ContextIconMenu", 1).Address;
            if(request.IsHandOverEnabled) { if(EzThrottler.Throttle("Caravan.HandOver", 700)) request.HandOver(); }
            else if(menu != null && menu->IsVisible)
            {
                if(EzThrottler.Throttle("Caravan.RequestPick", 500)) { Callback.Fire(menu, false, 0, 0, 1021003, 0, 0); requestSlot++; }
            }
            else if(EzThrottler.Throttle("Caravan.RequestSlot", 700))
            {
                if(requestSlot > 4) { requestSlot = 0; Problem = "could not fill a quest hand-in (is the item in the inventory?)"; }
                Callback.Fire(request.Base, false, 2, requestSlot, 0, 0);
            }
            return;
        }
        requestSlot = 0;
        if(!InEvent) return;

        // An NPC with several things to say: pick the line for our quest or destination, otherwise the first.
        if(GenericHelpers.TryGetAddonMaster<AddonMaster.SelectIconString>(out var icon) && icon.IsAddonReady && icon.EntryCount > 0)
        {
            if(!EzThrottler.Throttle("Caravan.Pick", 500)) return;
            foreach(var e in icon.Entries) if(Matches(e.Text, questName) || Matches(e.Text, travelHint)) { LastMenu = $"took \"{e.Text}\""; e.Select(); return; }
            var iconLines = icon.Entries.Select(e => e.Text).ToList();
            var iconTake = NextLine(iconLines);
            LastMenu = $"took \"{iconLines[iconTake]}\" from: {string.Join(" | ", iconLines)}";
            icon.Entries[iconTake].Select();
            return;
        }
        if(GenericHelpers.TryGetAddonMaster<AddonMaster.SelectString>(out var pick) && pick.IsAddonReady && pick.EntryCount > 0)
        {
            if(!EzThrottler.Throttle("Caravan.Pick", 500)) return;
            if(WantInstance is > 0 and < 10)
            {
                // Changing instance: first "Travel to Instanced Area.", then the line carrying that instance's number symbol.
                var symbol = (char)(0xE0B0 + WantInstance);
                foreach(var e in pick.Entries) if(e.Text.Contains(symbol)) { e.Select(); return; }
                foreach(var e in pick.Entries) if(Matches(e.Text, TravelLine) || Matches(e.Text, "Travel to Instanced Area")) { e.Select(); return; }
            }
            foreach(var e in pick.Entries) if(Matches(e.Text, questName) || Matches(e.Text, travelHint)) { LastMenu = $"took \"{e.Text}\""; e.Select(); return; }
            // An aetheryte's own menu (aethernet, home point...): nothing there is for the quest, so take the last line, Cancel.
            var aetheryte = Svc.Targets.Target?.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Aetheryte;
            var lines = pick.Entries.Select(e => e.Text).ToList();
            var take = aetheryte ? lines.Count - 1 : NextLine(lines);
            LastMenu = $"took \"{lines[take]}\" from: {string.Join(" | ", lines)}";
            pick.Entries[take].Select();
        }
    }

    private static bool Matches(string text, string wanted) => wanted.Length > 0 && text.Contains(wanted, StringComparison.OrdinalIgnoreCase);
}

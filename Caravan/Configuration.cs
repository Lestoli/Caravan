using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using ECommons.DalamudServices;

namespace Caravan;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Local port the clients on this PC use to find each other. The first client to start hosts it.</summary>
    public int Port = 49011;
    /// <summary>Content id of the group leader. 0 = whoever has the lowest id.</summary>
    public ulong LeaderCid = 0;

    /// <summary>The leader stops and waits when anyone is further behind than this (yalms).</summary>
    public float StragglerDistance = 25f;
    /// <summary>Nobody moves on after a fight until every member is above this HP %.</summary>
    public int RestHpPercent = 70;
    /// <summary>How close followers try to stay to the leader while travelling (yalms).</summary>
    public float FollowDistance = 4f;

    /// <summary>Click through quest dialogue, accept and complete quests. Turn off if another plugin does this for you.</summary>
    public bool HandleDialogue = true;
    public bool SkipCutscenes = true;
    /// <summary>Use Caravan's own basic attacks and heals. Turn off if a rotation plugin is driving combat.</summary>
    public bool BuiltInCombat = true;
    /// <summary>Walk out of enemy area attacks.</summary>
    public bool DodgeAttacks = true;
    /// <summary>Teleport to an attuned aetheryte when the next objective is in another zone.</summary>
    public bool UseTeleport = true;
    /// <summary>Accept party invites from the group leader automatically.</summary>
    public bool AutoJoinParty = true;
    public bool Sprint = true;
    /// <summary>Ride a mount on long walks once the character has one.</summary>
    public bool UseMount = true;
    /// <summary>Do the current class's quests as they become available, before carrying on with the story.</summary>
    public bool DoClassQuests = true;
    /// <summary>Split into parties of four and queue for dungeons and trials the story asks for.</summary>
    public bool DoDuties = true;
    /// <summary>Queue with the Unrestricted Party setting (needed when a party of four is not 1 tank, 1 healer, 2 damage).</summary>
    public bool UnrestrictedParty = false;
    /// <summary>When a crowded zone is split into instances, move to the instance the main client is in.</summary>
    public bool SameInstance = true;
    /// <summary>Release the game's two-client lock when Caravan loads, so more than two clients can run on this PC.</summary>
    public bool ManyClients = true;
    /// <summary>Form, split and re-join parties automatically.</summary>
    public bool ManageParty = true;
    /// <summary>Characters on full (paid) accounts. Only these can send party invites.</summary>
    public System.Collections.Generic.HashSet<ulong> FullAccounts = new();

    // ---- windows ----
    /// <summary>Character whose client is the main (big) window. 0 = the leader.</summary>
    public ulong MainCid = 0;
    public int Layout = 1;
    public int LayoutMonitor = 0;
    public bool Borderless = true;
    /// <summary>Leave the taskbar visible.</summary>
    public bool KeepTaskbar = true;
    public bool MuteOthers = false;
    /// <summary>Old "limit to 30 fps" option; replaced by <see cref="OthersFps"/>.</summary>
    public bool SlowOthers = false;
    /// <summary>Put the character's name in the window title (taskbar, Alt-Tab).</summary>
    public bool NameWindows = true;
    /// <summary>Set once windows have been arranged, so changing the main window re-arranges them.</summary>
    public bool Arranged = false;
    /// <summary>Who has which window slot, as sent out by the last "Arrange all windows". Slot 0 is the main window.</summary>
    public List<ulong> WindowOrder = new();
    /// <summary>Take the slot again after a restart, and make room when another client starts, without pressing Arrange.</summary>
    public bool AutoArrange = true;
    public bool TouchedSound = false;
    public bool TouchedFps = false;

    // ---- performance: these apply to every client except the main one ----
    /// <summary>Frame rate cap. 0 = no cap.</summary>
    public int OthersFps = 0;
    /// <summary>Frame rate cap for the main client itself. 0 = no cap. An uncapped main client takes the graphics card from the rest.</summary>
    public int MainFps = 0;
    /// <summary>Lowest 3D resolution, shadows and effects.</summary>
    public bool LowGraphics = false;
    /// <summary>Draw the fewest characters the game allows. Can hide people and NPCs in a crowd.</summary>
    public bool FewObjects = false;
    /// <summary>Below-normal processor priority.</summary>
    public bool LowPriority = false;
    /// <summary>Hide the game's interface and chat: everything on the other clients, everything but the quest list and Main Scenario guide on the main one.</summary>
    public bool HideUi = false;
    /// <summary>Give each client its own processor cores.</summary>
    public bool PinCores = false;
    public int CoresEach = 2;
    /// <summary>This client's own graphics settings from before they were lowered, by setting name.</summary>
    public Dictionary<string, uint> NormalGraphics = new();
    public bool TouchedPriority = false;
    public bool TouchedCores = false;

    public void Save() => Svc.PluginInterface.SavePluginConfig(this);
}

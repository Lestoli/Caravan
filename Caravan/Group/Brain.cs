using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Caravan.Game;
using Caravan.Net;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using ECommons.Automation;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Caravan.Group;

/// <summary>
/// One of these runs in every client. It shares this character's state with the others, and decides what
/// this character does right now: follow the leader, fight what the group is fighting, or do its quest step.
///
/// The rules that keep the group safe:
///  - The group always heads for the objective of whoever is furthest behind in the story.
///  - The leader does not travel while anyone is far behind, dead, hurt, or still loading in.
///  - Anything that attacks one member is attacked by all of them.
///  - A member only uses a quest objective once it has arrived there with the group.
/// </summary>
public sealed unsafe class Brain : IDisposable
{
    /// <summary>This client's Caravan version. Every client should be on the same one.</summary>
    public static readonly string Version = typeof(Brain).Assembly.GetName().Version?.ToString() ?? "";

    private readonly Configuration config;
    private readonly Link link;
    private readonly Nav nav = new();
    private readonly Combat combat;
    private readonly Dodge dodge = new();
    public Rotation.Engine Rotations { get; }
    private readonly Dictionary<ulong, int> dutyTries = new();
    private long dutyDoneTick;
    private uint exitZone, exitTo, exitFailedZone;
    private Vector3 exitFrom;
    private long exitArrived;
    private long lastCastTick;

    public readonly Dictionary<ulong, MemberState> Others = new();
    public MemberState Me { get; } = new();
    public Order Order { get; private set; } = new();
    public bool Running { get; private set; }
    public string Status { get; private set; } = "Idle";
    public string LinkState => link.State;
    public bool NavInstalled => nav.Installed;
    public bool NavReady => nav.Ready;

    private long lastTick, lastState, lastOrder, lastObjective, lastRally;
    // windows and performance
    private int placedCount;            // how many slots there were when this window was last placed
    private long arrangeAt, placeCheckAt, roleSince;
    private bool? roleLow;              // null until this client has worked out whether it is a background client
    private readonly Dictionary<ulong, long> lastSeen = new();   // when each character's client last reported, kept after it drops off the list
    private int instanceTries;          // times the aetheryte was used to change instance without getting there
    private byte instanceTriedFor;
    private long instanceGiveUpUntil;
    private bool showInterface;         // "UI" was pressed for this character: its interface stays visible until pressed again
    private Objective? lastUsedFor;
    private ulong lastUsedId;
    private int useCount;

    public Brain(Configuration config)
    {
        this.config = config;
        if(config.SlowOthers) { config.SlowOthers = false; if(config.OthersFps == 0) config.OthersFps = 30; }
        link = new Link(config.Port);
        Rotations = new Rotation.Engine(System.IO.Path.Combine(Svc.PluginInterface.GetPluginConfigDirectory(), "rotations"));
        combat = new Combat(nav, Rotations);
        Svc.DutyState.DutyCompleted += OnDutyCompleted;
        Svc.ClientState.TerritoryChanged += OnTerritoryChanged;
    }

    private void OnDutyCompleted(Dalamud.Game.DutyState.IDutyStateEventArgs args) => dutyDoneTick = Environment.TickCount64;
    private void OnTerritoryChanged(uint zone) { dutyDoneTick = 0; dutyTries.Clear(); exitZone = 0; exitFailedZone = 0; exitArrived = 0; }

    public ulong LeaderCid
    {
        get
        {
            if(config.LeaderCid != 0 && (config.LeaderCid == Me.Cid || Others.ContainsKey(config.LeaderCid))) return config.LeaderCid;
            var min = Me.Cid;
            foreach(var k in Others.Keys) if(k < min || min == 0) min = k;
            return min;
        }
    }
    public bool IsLeader => Me.Cid != 0 && LeaderCid == Me.Cid;
    public MemberState? Leader => IsLeader ? Me : Others.GetValueOrDefault(LeaderCid);
    public IEnumerable<MemberState> Everyone => Others.Values.Prepend(Me).OrderBy(m => m.Role).ThenBy(m => m.Cid);

    // ---- commands from the window, sent to every client ----
    public void SetRunning(bool run) { link.Send(new Packet { T = "c", Cmd = run ? "run" : "stop" }); ApplyRunning(run); }
    public void SetLeader(ulong cid) { link.Send(new Packet { T = "c", Cmd = "leader", Arg = cid }); config.LeaderCid = cid; config.Save(); }
    // ---- problem report ----
    /// <summary>Every client writes what it sees to a text file in the repos folder, so a stuck step can be worked out from it.</summary>
    public void WriteReports()
    {
        link.Send(new Packet { T = "c", Cmd = "report" });
        WriteReport();
    }

    public string ReportFolder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos", "caravan-reports");

    private void WriteReport()
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {Me.Name}  job {Me.Job} level {Me.Level}  {(IsLeader ? "LEADER" : "follower")}  running {Running}");
            sb.AppendLine($"Instance {Me.Inst} (main or leader here is in {InstanceAnchor(Me.Zone)?.Inst.ToString() ?? "-"})");
            sb.AppendLine($"Zone {Me.Zone} \"{QuestInfo.ZoneName(Me.Zone)}\" at {Me.X:F1},{Me.Y:F1},{Me.Z:F1}  hp {Me.HpPct:F0}%");
            sb.AppendLine($"Doing: {Status}");
            sb.AppendLine($"Own objective: {Me.Obj?.ToString() ?? "none"}{(Me.Obj != null ? $"  target {Me.Obj.DataId} radius {Me.Obj.Radius:F1}" : "")}");
            sb.AppendLine($"Quest problem: {QuestInfo.Problem}   Window problem: {Dialogs.Problem}");
            sb.AppendLine($"Target: {Svc.Targets.Target?.Name.ToString() ?? "none"}   Last menu: {Dialogs.LastMenu}   Times this step's object was used: {useCount}");
            sb.AppendLine($"Game window: {Screens.Describe()}");
            sb.AppendLine($"Window slot {WindowOrder().IndexOf(Me.Cid)} of {WindowOrder().Count}, layout {config.Layout}, main {(Me.Cid == MainCid ? "yes" : "no")}, frame cap {Frugal.FpsCap}, placing problem: {Screens.Problem}");
            sb.AppendLine($"Group objective: {Order.Rally?.ToString() ?? "none"}   hold: {Order.Hold} {Order.Note}");
            sb.AppendLine($"vnavmesh installed {nav.Installed} ready {nav.Ready} stuck {nav.Stuck}   linked: {1 + Others.Count}   party size {Svc.Party.Length}");
            sb.Append("Conditions:");
            foreach(var flag in Enum.GetValues<ConditionFlag>()) if(Svc.Condition[flag]) sb.Append(' ').Append(flag);
            sb.AppendLine();
            sb.Append("Open windows:");
            foreach(var name in new[] { "Talk", "SelectYesno", "SelectString", "SelectIconString", "JournalAccept", "JournalResult", "Request", "ContentsFinderConfirm", "CutSceneSelectString", "SelectOk" })
                if(Svc.GameGui.GetAddonByName(name, 1).Address != nint.Zero) sb.Append(' ').Append(name);
            sb.AppendLine();
            sb.Append(QuestInfo.Describe());
            sb.AppendLine("Things within 40 yalms:");
            foreach(var o in Svc.Objects.Where(o => Vector3.Distance(o.Position, Me.Pos) < 40f).OrderBy(o => Vector3.Distance(o.Position, Me.Pos)).Take(60))
                sb.AppendLine($"  {o.ObjectKind} id {o.BaseId} \"{o.Name}\" {Vector3.Distance(o.Position, Me.Pos):F1}y at {o.Position.X:F1},{o.Position.Y:F1},{o.Position.Z:F1} targetable {o.IsTargetable} icon {((GameObjectStruct*)o.Address)->NamePlateIconId}");
            System.IO.Directory.CreateDirectory(ReportFolder);
            System.IO.File.WriteAllText(System.IO.Path.Combine(ReportFolder, Me.Name.Replace(' ', '_') + ".txt"), sb.ToString());
        }
        catch(Exception ex) { Svc.Log.Error(ex, "Caravan: report failed"); }
    }

    // ---- windows ----
    public ulong MainCid => config.MainCid != 0 && (config.MainCid == Me.Cid || Others.ContainsKey(config.MainCid)) ? config.MainCid : LeaderCid;

    /// <summary>
    /// Who has which slot: the order sent out by the last "Arrange all windows", then anyone who has linked since
    /// (lowest id first). Every client holds the same list, so no two windows can land in the same slot. A
    /// character that is not online keeps its slot until Arrange is pressed again, so windows do not jump about
    /// when a client is on a loading screen or is being restarted.
    /// </summary>
    private List<ulong> WindowOrder()
    {
        var order = config.WindowOrder.ToList();
        // Nothing arranged with this version yet: keep the main window in slot 0.
        var first = order.Count == 0 ? MainCid : 0;
        var late = Everyone.Select(m => m.Cid).Where(c => c != 0 && !order.Contains(c)).OrderBy(c => c == first ? 0 : 1).ThenBy(c => c).ToList();
        order.AddRange(late);
        return order;
    }

    private ulong ArrangeArg() => (ulong)(uint)(config.Layout & 0xFF) | (ulong)(uint)(config.LayoutMonitor & 0xFF) << 8 | (config.Borderless ? 1UL << 16 : 0)
        | (config.KeepTaskbar ? 1UL << 17 : 0) | (config.MuteOthers ? 1UL << 18 : 0);

    /// <summary>Tell every client to take its place in the chosen layout. This client decides who goes where.</summary>
    /// <param name="byHand">True for the Arrange button: minimised clients come back. False leaves them minimised.</param>
    public void ArrangeWindows(bool byHand = true)
    {
        // Main window first, then tanks, healers, damage.
        var main = MainCid;
        var order = Everyone.Where(m => m.Cid != 0).OrderBy(m => m.Cid == main ? 0 : 1).ThenBy(m => m.Role).ThenBy(m => m.Cid).Select(m => m.Cid).ToList();
        var arg = ArrangeArg();
        link.Send(new Packet { T = "c", Cmd = byHand ? "arrange" : "order", Arg = arg, List = order });
        ApplyArrange(arg, order, byHand);
    }

    public void SetMainWindow(ulong cid)
    {
        link.Send(new Packet { T = "c", Cmd = "main", Arg = cid });
        ApplyMain(cid);
        if(config.Arranged) ArrangeWindows(false);
    }

    /// <summary>Send every client except the main one to the taskbar. "Arrange all windows" brings them back.</summary>
    public void MinimiseOthers()
    {
        link.Send(new Packet { T = "c", Cmd = "min" });
        ApplyMinimise();
    }

    private void ApplyMinimise()
    {
        if(Me.Cid == 0 || Me.Cid == MainCid) return;
        Screens.Minimise();
    }

    /// <summary>Bring another character's client to the front.</summary>
    public void FocusClient(MemberState m)
    {
        if(m == Me) { Screens.Focus(); return; }
        Screens.AllowFocus(m.Pid);
        link.Send(new Packet { T = "c", Cmd = "focus", Arg = m.Cid });
    }

    /// <param name="byHand">True for the Arrange button, false when the leader is only making room for a newcomer.</param>
    private void ApplyArrange(ulong arg, List<ulong>? order, bool byHand)
    {
        config.Layout = (int)(arg & 0xFF);
        config.LayoutMonitor = (int)(arg >> 8 & 0xFF);
        config.Borderless = (arg >> 16 & 1) != 0;
        config.KeepTaskbar = (arg >> 17 & 1) != 0;
        config.MuteOthers = (arg >> 18 & 1) != 0;
        if(order != null && order.Count > 0)
        {
            config.WindowOrder = order.ToList();
            config.MainCid = order[0];
        }
        config.Arranged = true;
        config.Save();
        // The Arrange button brings every window back, and the main window is never left minimised.
        PlaceMyWindow(byHand || Me.Cid == MainCid);
        ApplyRole();
    }

    private void ApplyMain(ulong cid)
    {
        config.MainCid = cid;
        config.Save();
        ApplyRole();
    }

    /// <param name="restore">Bring the window back if it is minimised. Otherwise a minimised window is left alone.</param>
    private void PlaceMyWindow(bool restore = false)
    {
        if(Me.Cid == 0) return;
        var order = WindowOrder();
        placedCount = order.Count;
        arrangeAt = 0;
        var slots = Screens.Slots(config.Layout, config.LayoutMonitor, config.KeepTaskbar, order.Count);
        var mine = order.IndexOf(Me.Cid);
        if(mine >= 0 && mine < slots.Count && (restore || !Screens.Minimised))
        {
            Screens.Place(slots[mine], config.Borderless);
            placeCheckAt = Environment.TickCount64 + 1500;
        }
        var main = Me.Cid == MainCid;
        // Only touch sound if the option is on, or was on and needs undoing.
        Screens.Quiet(config.MuteOthers ? !main : config.TouchedSound ? false : null, null);
        config.TouchedSound = config.MuteOthers;
        config.Save();
    }

    /// <summary>
    /// Runs a few times a second. Takes this client's slot again after a restart and makes room when another
    /// client links, and checks that the game left the window where it was put.
    /// </summary>
    private void WatchWindows(long now)
    {
        if(placeCheckAt != 0 && now >= placeCheckAt) { placeCheckAt = 0; Screens.Check(); }
        if(!config.Arranged || !config.AutoArrange) { arrangeAt = 0; return; }
        // Someone new needs a slot (or this client has only just logged in). Wait a moment so the others can link first.
        if(arrangeAt == 0 && WindowOrder().Count != placedCount) arrangeAt = now + 2500;
        if(arrangeAt == 0 || now < arrangeAt) return;
        arrangeAt = 0;
        if(IsLeader && Others.Count > 0)
        {
            // The leader hands out the slots, so a client that missed the last Arrange ends up with the same list as the rest.
            var order = WindowOrder();
            var arg = ArrangeArg();
            link.Send(new Packet { T = "c", Cmd = "order", Arg = arg, List = order });
            ApplyArrange(arg, order, false);
        }
        else PlaceMyWindow();
    }

    // ---- performance ----

    /// <summary>Send the performance options chosen on this client to every client.</summary>
    public void SetPerformance()
    {
        var arg = (ulong)(uint)Math.Clamp(config.OthersFps, 0, 255) | (config.LowGraphics ? 1UL << 8 : 0) | (config.FewObjects ? 1UL << 9 : 0)
            | (config.LowPriority ? 1UL << 10 : 0) | (config.PinCores ? 1UL << 11 : 0) | (ulong)(uint)Math.Clamp(config.CoresEach, 1, 15) << 12
            | (config.HideUi ? 1UL << 16 : 0) | (ulong)(uint)Math.Clamp(config.MainFps, 0, 255) << 17;
        link.Send(new Packet { T = "c", Cmd = "perf", Arg = arg });
        ApplyPerformance(arg);
    }

    private void ApplyPerformance(ulong arg)
    {
        config.OthersFps = (int)(arg & 0xFF);
        config.LowGraphics = (arg >> 8 & 1) != 0;
        config.FewObjects = (arg >> 9 & 1) != 0;
        config.LowPriority = (arg >> 10 & 1) != 0;
        config.PinCores = (arg >> 11 & 1) != 0;
        config.CoresEach = Math.Max(1, (int)(arg >> 12 & 0xF));
        config.HideUi = (arg >> 16 & 1) != 0;
        config.MainFps = (int)(arg >> 17 & 0xFF);
        showInterface = false;
        config.Save();
        ApplyRole();
    }

    /// <summary>The main client's graphics as they are now become its normal look (after changing them by hand).</summary>
    public void RememberGraphics()
    {
        Frugal.RememberGraphics(config);
        config.Save();
    }

    /// <summary>
    /// Is this the main client, for the performance options? Uses the main window chosen with Arrange or "Main" even
    /// while that client is off the list for a moment, so a loading screen does not make another client take over.
    /// </summary>
    private bool IsMainClient => Me.Cid != 0 && Me.Cid == (config.MainCid != 0 ? config.MainCid : LeaderCid);

    /// <summary>Main client: full speed and its normal graphics. Any other client: whatever the performance options say.</summary>
    private void ApplyRole()
    {
        if(Me.Cid == 0) return;
        var low = !IsMainClient;
        roleLow = low;
        roleSince = 0;
        if(config.TouchedFps) { Screens.Quiet(null, false); config.TouchedFps = false; }   // undo the old 30 fps option
        Frugal.FpsCap = Math.Clamp(low ? config.OthersFps : config.MainFps, 0, 255);
        Frugal.CapWhenFocused = !low;
        Frugal.ApplyGraphics(config, low);
        Frugal.ApplyProcess(config, low, WindowOrder().IndexOf(Me.Cid) - 1);
        config.Save();
    }

    /// <summary>
    /// Called every frame. With the option on, a background client shows no interface at all and the main client
    /// shows only the quest list and Main Scenario guide. A character that is waiting for a click, or whose "UI"
    /// button was pressed, shows everything.
    /// </summary>
    public void EveryFrame()
    {
        var mode = 0;
        var needsClick = Running && Dialogs.Problem.Length > 0;
        if(config.HideUi && !showInterface && !needsClick && roleLow != null) mode = roleLow.Value ? 1 : 2;
        Frugal.Interface(mode);
    }

    /// <summary>Show one character's interface while the rest stay hidden, or hide it again.</summary>
    public void ToggleInterface(MemberState m)
    {
        if(m == Me) showInterface = !showInterface;
        else link.Send(new Packet { T = "c", Cmd = "ui", Arg = m.Cid });
    }

    /// <summary>Notices when this client becomes, or stops being, the main one (the main window was swapped, or the leader changed).</summary>
    private void WatchRole(long now)
    {
        var low = !IsMainClient;
        if(roleLow == low) { roleSince = 0; return; }
        if(roleSince == 0) roleSince = now;
        // Slowing down happens quickly. Speeding up waits, so that a main client which is only on a loading
        // screen does not hand its role to another client for a few seconds.
        var wait = roleLow == null || low ? 3000 : 20000;
        if(now - roleSince >= wait) ApplyRole();
    }

    public void SetFullAccount(ulong cid, bool full)
    {
        link.Send(new Packet { T = "c", Cmd = full ? "full+" : "full-", Arg = cid });
        if(full) config.FullAccounts.Add(cid); else config.FullAccounts.Remove(cid);
        config.Save();
    }

    private void ApplyRunning(bool run)
    {
        Running = run;
        if(!run) { nav.Stop(); Status = "Stopped"; }
    }

    public void Update()
    {
        while(link.TryReceive(out var p)) Handle(p);

        var now = Environment.TickCount64;
        if(now - lastTick < 100) return;
        lastTick = now;
        if(!Player.Available || Player.Object == null) { Status = "Not logged in"; return; }

        RefreshMe(now);
        foreach(var gone in Others.Where(kv => now - kv.Value.SeenTick > 5000).Select(kv => kv.Key).ToList()) Others.Remove(gone);
        WatchWindows(now);
        WatchRole(now);

        Me.Status = Status;
        if(now - lastState > 200) { lastState = now; link.Send(new Packet { T = "s", S = Me }); }
        if(IsLeader)
        {
            LeaderThink(now);
            if(now - lastOrder > 250) { lastOrder = now; link.Send(new Packet { T = "o", O = Order }); }
        }

        if(!Running) return;
        try { Act(); }
        catch(Exception ex) { Status = "Error: " + ex.Message; Svc.Log.Error(ex, "Caravan"); }
    }

    private void Handle(Packet p)
    {
        switch(p.T)
        {
            case "s" when p.S != null && p.S.Cid != 0 && p.S.Cid != Me.Cid:
                p.S.SeenTick = Environment.TickCount64;
                var away = lastSeen.TryGetValue(p.S.Cid, out var seen) ? p.S.SeenTick - seen : long.MaxValue;
                lastSeen[p.S.Cid] = p.S.SeenTick;
                // A client that has just started may hold an old window order: have the slots handed out again.
                // One that only dropped off for a loading screen is left where it is.
                if(!Others.ContainsKey(p.S.Cid) && away > 30000 && config.Arranged && config.AutoArrange && arrangeAt == 0) arrangeAt = p.S.SeenTick + 2500;
                Others[p.S.Cid] = p.S;
                break;
            case "o" when p.O != null && p.O.Leader == LeaderCid && !IsLeader:
                Order = p.O;
                break;
            case "c" when p.Cmd == "run": ApplyRunning(true); break;
            case "c" when p.Cmd == "stop": ApplyRunning(false); break;
            case "c" when p.Cmd == "leader": config.LeaderCid = p.Arg; config.Save(); break;
            case "c" when p.Cmd == "report": WriteReport(); break;
            case "c" when p.Cmd == "arrange": ApplyArrange(p.Arg, p.List, true); break;
            case "c" when p.Cmd == "order": ApplyArrange(p.Arg, p.List, false); break;
            case "c" when p.Cmd == "main": ApplyMain(p.Arg); break;
            case "c" when p.Cmd == "focus" && p.Arg == Me.Cid: Screens.Focus(); break;
            case "c" when p.Cmd == "perf": ApplyPerformance(p.Arg); break;
            case "c" when p.Cmd == "min": ApplyMinimise(); break;
            case "c" when p.Cmd == "ui" && p.Arg == Me.Cid: showInterface = !showInterface; break;
            case "c" when p.Cmd == "full+": config.FullAccounts.Add(p.Arg); break;
            case "c" when p.Cmd == "full-": config.FullAccounts.Remove(p.Arg); break;
        }
    }

    public static bool InDuty => Svc.Condition[ConditionFlag.BoundByDuty] || Svc.Condition[ConditionFlag.BoundByDuty56] || Svc.Condition[ConditionFlag.BoundByDuty95];
    private static bool Loading => Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51];
    private static bool Occupied => Loading || Dialogs.InCutscene || Svc.Condition[ConditionFlag.OccupiedInQuestEvent] || Svc.Condition[ConditionFlag.OccupiedInEvent]
        || Svc.Condition[ConditionFlag.Occupied] || Svc.Condition[ConditionFlag.Occupied33];

    private void RefreshMe(long now)
    {
        var pc = Player.Object!;
        if(Me.Cid != Player.CID && config.NameWindows) Screens.SetTitle($"{pc.Name} - FINAL FANTASY XIV");
        Me.Cid = Player.CID;
        Me.Pid = Screens.ProcessId;
        Me.Ver = Version;
        Me.EntityId = pc.EntityId;
        Me.Name = pc.Name.ToString();
        Me.World = (ushort)pc.HomeWorld.RowId;
        Me.Job = pc.ClassJob.RowId;
        Me.Role = pc.ClassJob.ValueNullable?.Role switch { 1 => 0, 4 => 1, _ => 2 };
        Me.Level = pc.Level;
        Me.Hp = pc.CurrentHp;
        Me.MaxHp = pc.MaxHp;
        Me.Zone = Svc.ClientState.TerritoryType;
        Me.Inst = (byte)Math.Min(255u, UIState.Instance()->PublicInstance.InstanceId);
        Me.X = pc.Position.X; Me.Y = pc.Position.Y; Me.Z = pc.Position.Z;
        Me.Combat = Svc.Condition[ConditionFlag.InCombat];
        Me.Dead = Svc.Condition[ConditionFlag.Unconscious];
        Me.Busy = Occupied;
        if(now - lastObjective > 500 && !Loading)
        {
            lastObjective = now;
            Me.Obj = QuestInfo.Read(config);
            Me.Rank = QuestInfo.Rank(Me.Obj);
        }
    }

    // ---- leader: choose where the group goes, and whether it is safe to go ----
    private void LeaderThink(long now)
    {
        Order.Leader = Me.Cid;
        if(now - lastRally > 1000)
        {
            lastRally = now;
            // Keep the current rally point for as long as anyone still needs it; then go to the objective of whoever is furthest behind.
            if(Order.Rally == null || !Everyone.Any(m => Order.Rally.Same(m.Obj)))
                Order.Rally = Everyone.Where(m => m.Obj != null).OrderBy(m => m.Rank).ThenBy(m => m.Cid).FirstOrDefault()?.Obj;
        }

        var note = "";
        var anyCombat = Everyone.Any(m => m.Combat);
        var anchor = config.SameInstance ? InstanceAnchor(Me.Zone) : null;
        foreach(var m in Others.Values)
        {
            if(m.Dead) { note = $"{m.Name} is down"; break; }
            if(m.Zone != Me.Zone) { if(Order.Rally != null && Me.Zone == Order.Rally.Zone) { note = $"Waiting for {m.Name} to reach this zone"; break; } continue; }
            // Same zone but another copy of it: they cannot see each other until it has moved over.
            if(anchor != null && m.Inst != 0 && m.Inst != anchor.Inst && !m.InstStuck) { note = $"Waiting for {m.Name} to change to instance {anchor.Inst}"; break; }
            if(Vector3.Distance(m.Pos, Me.Pos) > config.StragglerDistance) { note = $"Waiting for {m.Name} to catch up"; break; }
            if(!anyCombat && m.HpPct < config.RestHpPercent) { note = $"Resting ({m.Name} is hurt)"; break; }
        }
        Order.Hold = note.Length > 0;
        Order.Note = note;
    }

    // ---- parties ----
    /// <summary>
    /// Who I should be partied with and who sends the invites. Every client works this out the same way from the
    /// same list, so nobody has to be told. One party normally; two parties of up to four when the objective is a duty.
    /// Only characters ticked as full accounts invite (free trials cannot).
    /// </summary>
    public (List<MemberState> Group, MemberState Inviter) MyGroup(bool duty)
    {
        var all = Everyone.OrderBy(m => m.Cid).ToList();
        var fulls = all.Where(m => config.FullAccounts.Contains(m.Cid)).ToList();
        var lead = all.FirstOrDefault(m => m.Cid == LeaderCid) ?? Me;
        var invA = fulls.Count == 0 || fulls.Contains(lead) ? lead : fulls[0];
        if(!duty || all.Count <= 4) return (all, invA);

        var invB = fulls.FirstOrDefault(m => m != invA) ?? all.First(m => m != invA);
        var a = new List<MemberState> { invA };
        var b = new List<MemberState> { invB };
        foreach(var role in new byte[] { 0, 1, 2 })
            foreach(var m in all.Where(m => m.Role == role && m != invA && m != invB))
            {
                // Each role goes where there are fewer of it, as long as there is room.
                var ca = a.Count(x => x.Role == role);
                var cb = b.Count(x => x.Role == role);
                var toA = a.Count < 4 && (b.Count >= 4 || ca < cb || (ca == cb && a.Count <= b.Count));
                (toA ? a : b).Add(m);
            }
        return a.Contains(Me) ? (a, invA) : (b, invB);
    }

    /// <summary>Leaves a party we should not be in and (inviter only) invites whoever is missing. True when the party is right.</summary>
    private bool ManageParty(List<MemberState> group, MemberState inviter)
    {
        var want = group.Where(m => m != Me).Select(m => m.Cid).ToHashSet();
        var have = new HashSet<ulong>();
        foreach(var p in Svc.Party) if((ulong)p.ContentId != Me.Cid) have.Add((ulong)p.ContentId);
        var complete = want.SetEquals(have);
        if(complete || !config.ManageParty || InDuty || !EzThrottler.Throttle("Caravan.Party", 2000)) return complete;

        // Someone in the party who should not be there: a linked character that belongs in the other party, or a
        // stranger. A character whose client only dropped off the list for a moment (a loading screen, a stall)
        // is still one of us; leaving the party over it is what made everyone leave and re-join.
        var tick = Environment.TickCount64;
        bool Stray(ulong c) => !want.Contains(c) && (Others.ContainsKey(c) || !lastSeen.TryGetValue(c, out var t) || tick - t > 120000);
        var wrong = have.Any(Stray) || (have.Count > 0 && inviter != Me && !have.Contains(inviter.Cid));
        if(wrong)
        {
            Chat.ExecuteCommand("/leave");
            Dialogs.ConfirmLeaveUntil = Environment.TickCount64 + 3000;
            return false;
        }
        if(inviter != Me) return false;
        var proxy = InfoProxyPartyInvite.Instance();
        if(proxy == null) return false;
        foreach(var m in group)
        {
            if(m == Me || have.Contains(m.Cid) || !EzThrottler.Throttle($"Caravan.Invite.{m.Cid}", 10000)) continue;
            var name = System.Text.Encoding.UTF8.GetBytes(m.Name + "\0");
            fixed(byte* n = name) proxy->InviteToParty(m.Cid, n, m.World);
            break; // one invite per pass
        }
        return false;
    }

    // ---- every client: what do I do right now ----
    private void Act()
    {
        var leader = Leader;
        var rally = Order.Rally;
        var dutyWanted = config.DoDuties && rally?.Kind == 2;
        var (party, inviter) = MyGroup(dutyWanted);
        var travelHint = rally != null && rally.Kind != 2 && rally.Zone != Me.Zone ? QuestInfo.ZoneName(rally.Zone) : "";
        var partyCids = new HashSet<ulong>();
        foreach(var p in Svc.Party) partyCids.Add((ulong)p.ContentId);
        // Only look for an invite while we are not already with our inviter.
        var wantInvite = inviter != Me && !partyCids.Contains(inviter.Cid) && !InDuty;
        var now = Environment.TickCount64;
        if(!config.SameInstance || !config.HandleDialogue) Dialogs.WantInstance = 0;
        if(config.HandleDialogue) Dialogs.Tick(config, Me.Obj?.Name ?? "", wantInvite ? inviter.Name : "", travelHint);

        if(Me.Dead) { nav.Stop(); Status = "Down"; return; }
        if(Occupied && Dialogs.WantInstance != 0) { Status = "Changing instance"; return; }
        if(Occupied) { Status = Dialogs.Problem.Length > 0 ? "STUCK: " + Dialogs.Problem : Dialogs.InCutscene ? "In a cutscene" : Loading ? "Loading" : Svc.Targets.Target != null ? $"Talking to {Svc.Targets.Target.Name}" : "Talking"; return; }
        if(!nav.Installed) { Status = "vnavmesh is not installed"; return; }

        // Inside a dungeon, trial or solo duty: its own rules.
        if(InDuty) { DutyAct(Everyone.Where(m => m == Me || partyCids.Contains(m.Cid)).ToList()); return; }

        var partyReady = ManageParty(party, inviter);
        var group = new HashSet<uint>(Others.Values.Where(m => m.Zone == Me.Zone).Select(m => m.EntityId)) { Me.EntityId };

        // 1. Anything attacking one of us gets attacked by all of us.
        var enemy = Combat.FindEnemy(group);
        var dodging = config.DodgeAttacks && dodge.Tick(enemy?.Position);
        if(enemy != null)
        {
            if(Dismount()) return;
            combat.Fight(enemy, config.BuiltInCombat, group, !dodging);
            Status = dodging ? $"Dodging {dodge.Reason}" : combat.HasRotation ? $"Fighting {enemy.Name}" : $"Fighting {enemy.Name} (no rotation for this job yet)";
            return;
        }
        if(dodging) { Status = $"Dodging {dodge.Reason}"; return; }
        if(config.BuiltInCombat && !Svc.Condition[ConditionFlag.Mounted] && combat.Upkeep(group)) { Status = "Healing"; return; }
        if(Me.HpPct < config.RestHpPercent && !Me.Combat) { nav.Stop(); Status = "Resting"; return; }

        // Channelling something outside a fight (attuning, teleporting, mounting): stand still and let it finish.
        if(Player.IsCasting) { lastCastTick = Environment.TickCount64; nav.Stop(); Status = "Channelling"; return; }

        // A crowded zone is split into copies. Everyone has to be in the same one to see each other.
        if(config.SameInstance && config.HandleDialogue && JoinInstance(now)) return;

        if(rally == null) { nav.Stop(); Status = QuestInfo.Problem.Length > 0 ? "STUCK: " + QuestInfo.Problem : "Waiting for an objective"; return; }

        // The story wants a dungeon or trial: parties of four, then queue.
        if(rally.Kind == 2)
        {
            nav.Stop();
            if(!config.DoDuties) { Status = $"STUCK: \"{rally.Name}\" has to be cleared (duties are turned off)"; return; }
            if(!partyReady) { Status = $"Forming a party of {party.Count} for {rally.Name}"; return; }
            var finder = ContentsFinder.Instance();
            var state = finder->QueueInfo.QueueState;
            if(state != ContentsFinderQueueState.None) { Status = $"In the queue for {rally.Name}"; return; }
            Status = inviter == Me ? $"Queueing for {rally.Name}" : $"Waiting for {inviter.Name} to queue";
            if(inviter == Me && !party.Any(m => m.Busy || m.Dead) && EzThrottler.Throttle("Caravan.Queue", 15000))
            {
                finder->IsUnrestrictedParty = config.UnrestrictedParty;
                var id = rally.DataId;
                finder->QueueInfo.QueueDuties(&id, 1);
            }
            return;
        }
        if(!nav.Ready) { Status = "Waiting for vnavmesh to load this zone"; return; }

        var leaderHere = leader != null && leader != Me && leader.Zone == Me.Zone;
        var arrive = MathF.Max(rally.Radius, 2f) + 3f;

        // 2. Objective is in another zone.
        if(Me.Zone != rally.Zone)
        {
            if(leaderHere) { Follow(leader!); return; }
            if(IsLeader && Order.Hold) { nav.Stop(); Status = Order.Note; return; }
            ChangeZone(rally);
            return;
        }

        // 3. Travel there as a group.
        var dist = Vector3.Distance(Me.Pos, rally.Pos);
        if(IsLeader)
        {
            if(dist > arrive)
            {
                if(Order.Hold) { nav.Stop(); Status = Order.Note; }
                else Travel(rally.Pos, arrive - 1f, $"Leading the group to \"{rally.Name}\"");
                return;
            }
        }
        else
        {
            if(leaderHere && Vector3.Distance(leader!.Pos, rally.Pos) > arrive + 2f) { Follow(leader); return; }
            if(!leaderHere && leader != null && dist > arrive) { nav.Stop(); Status = $"Waiting for {leader.Name} to arrive"; return; }
            if(dist > arrive) { Travel(rally.Pos, arrive - 1f, $"Going to \"{rally.Name}\""); return; }
        }

        // 4. We are there. Do the step if it is ours, otherwise guard the others.
        if(rally.Same(Me.Obj)) { if(!Dismount()) DoObjective(rally, group); }
        else { nav.Stop(); Status = "Standing by while the others finish this step"; }
    }

    /// <summary>The character everyone shares an instance with in this zone: the main client if it is here, otherwise the leader.</summary>
    private MemberState? InstanceAnchor(uint zone)
    {
        var mainCid = MainCid;
        var main = Everyone.FirstOrDefault(m => m.Cid == mainCid);
        if(main != null && main.Zone == zone && main.Inst != 0) return main;
        var leader = Leader;
        return leader != null && leader.Zone == zone && leader.Inst != 0 ? leader : null;
    }

    /// <summary>
    /// In a different copy of the zone from the main client: walk to the aetheryte and pick the main client's
    /// instance from its menu (the menu itself is answered in Dialogs). True while that is going on.
    /// </summary>
    private bool JoinInstance(long now)
    {
        var anchor = InstanceAnchor(Me.Zone);
        if(anchor == null || anchor == Me || Me.Inst == 0 || anchor.Inst == Me.Inst || anchor.Inst > 9)
        {
            Dialogs.WantInstance = 0;
            instanceTries = 0;
            Me.InstStuck = false;
            return false;
        }
        var want = anchor.Inst;
        if(want != instanceTriedFor) { instanceTriedFor = want; instanceTries = 0; instanceGiveUpUntil = 0; }
        // It did not work several times in a row: stop trying for a while and carry on, so the group is not held up for good.
        if(now < instanceGiveUpUntil) { Dialogs.WantInstance = 0; Me.InstStuck = true; return false; }
        Me.InstStuck = false;
        var why = $"to join {anchor.Name} in instance {want}";
        if(!nav.Ready) { Status = "Waiting for vnavmesh to load this zone"; return true; }

        IGameObject? stone = null;
        var near = float.MaxValue;
        foreach(var o in Svc.Objects)
        {
            if(o.ObjectKind != ObjectKind.Aetheryte || !o.IsTargetable) continue;
            var d = Vector3.Distance(o.Position, Me.Pos);
            if(d < near) { near = d; stone = o; }
        }
        if(stone == null)
        {
            var spot = Routes.AetherytePosition(Me.Zone);
            if(spot == null) { nav.Stop(); Status = $"STUCK: cannot find this zone's aetheryte {why}"; return true; }
            Travel(spot.Value, 6f, $"Going to the aetheryte {why}");
            return true;
        }
        // An aetheryte cannot be walked into: count from its edge, not its middle.
        var reach = near - stone.HitboxRadius;
        if(reach > 3.5f && !(nav.Stuck && reach < 8f)) { Travel(stone.Position, 2.5f + stone.HitboxRadius, $"Going to the aetheryte {why}"); return true; }
        nav.Stop();
        if(Dismount()) return true;
        Status = $"Changing instance {why}";
        Dialogs.WantInstance = want;
        if(now - lastCastTick > 2500 && EzThrottler.Throttle("Caravan.Interact", 3000))
        {
            if(++instanceTries > 6)
            {
                instanceTries = 0;
                instanceGiveUpUntil = now + 300000;
                Dialogs.WantInstance = 0;
                Status = $"STUCK: could not change instance {why}";
                return true;
            }
            Svc.Targets.Target = stone;
            TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)stone.Address, false);
        }
        return true;
    }

    private void Follow(MemberState leader)
    {
        // Slot 0..6 around the leader so seven followers do not stand in one spot.
        var slot = Others.Keys.Count(c => c != leader.Cid && c < Me.Cid);
        var range = 1.5f + 0.5f * (slot % 7);
        var d = Vector3.Distance(Me.Pos, leader.Pos);
        if(d > config.FollowDistance + range) Travel(leader.Pos, range, $"Following {leader.Name}");
        else { nav.Stop(); Status = $"With {leader.Name}"; }
    }

    private void Travel(Vector3 dest, float range, string status)
    {
        if(config.Sprint && Vector3.Distance(Me.Pos, dest) > 25f && !Svc.Condition[ConditionFlag.Mounted] && EzThrottler.Throttle("Caravan.Sprint", 2000))
        {
            var am = ActionManager.Instance();
            if(am->GetActionStatus(ActionType.GeneralAction, 4) == 0) am->UseAction(ActionType.GeneralAction, 4);
        }
        if(config.UseMount && Vector3.Distance(Me.Pos, dest) > 40f && !Svc.Condition[ConditionFlag.Mounted] && !Me.Combat && !InDuty && Player.CanMount)
        {
            // Stand still to get on; carry on next tick once mounted.
            var am = ActionManager.Instance();
            if(Player.Mounting || Player.IsCasting) { Status = "Mounting"; return; }
            if(am->GetActionStatus(ActionType.GeneralAction, 9) == 0)
            {
                nav.Stop();
                if(EzThrottler.Throttle("Caravan.Mount", 2500)) am->UseAction(ActionType.GeneralAction, 9);
                Status = "Mounting";
                return;
            }
        }
        nav.MoveTo(dest, range);
        Status = nav.Stuck ? "STUCK: can't find a way forward (" + status + ")" : status;
    }

    private void ChangeZone(Objective rally)
    {
        if(config.UseTeleport && !Me.Combat)
        {
            foreach(var a in Svc.AetheryteList)
            {
                if(a.TerritoryId != rally.Zone) continue;
                nav.Stop();
                Status = "Teleporting";
                if(!Player.IsCasting && EzThrottler.Throttle("Caravan.Teleport", 8000)) Telepo.Instance()->Teleport(a.AetheryteId, a.SubIndex);
                return;
            }
        }
        // Walk: the game's map data says where this zone's exits are and where each leads.
        var exit = Routes.NextExit(Me.Zone, rally.Zone, Me.Pos);
        if(exit != null && exitFailedZone != Me.Zone)
        {
            if(exitZone != Me.Zone || exitTo != exit.Value.To) { exitZone = Me.Zone; exitTo = exit.Value.To; exitFrom = Me.Pos; exitArrived = 0; }
            var spot = nav.OnFloor(exit.Value.X, exit.Value.Z) ?? new Vector3(exit.Value.X, Me.Y, exit.Value.Z);
            var flat = Vector2.Distance(new(Me.X, Me.Z), new(exit.Value.X, exit.Value.Z));
            var name = QuestInfo.ZoneName(exit.Value.To);
            // "Arrived" also covers being as close as the walkable ground gets (the marker can sit just past the line).
            if(flat > 4f && !(nav.Stuck && flat < 20f) && exitArrived == 0) { Travel(spot, 1f, $"Heading for the exit to {name}"); return; }

            // At the exit marker: keep walking the way we were going to step over the line.
            var now = Environment.TickCount64;
            if(exitArrived == 0) exitArrived = now;
            if(now - exitArrived < 9000)
            {
                var along = new Vector3(spot.X - exitFrom.X, 0, spot.Z - exitFrom.Z);
                along = along.Length() > 0.5f ? Vector3.Normalize(along) : new Vector3(0, 0, 1);
                if(EzThrottler.Throttle("Caravan.ExitPush", 1500)) nav.WalkStraight(spot + along * 12f);
                Status = $"Stepping through the exit to {name}";
                return;
            }
            // Did not change zone: this exit needs someone to talk to (a ferry, a lift), or cannot be walked.
            exitFailedZone = Me.Zone;
            nav.Stop();
        }

        // No exit to walk through: look for a ferry, airship or similar that goes there.
        var warp = QuestInfo.WarpNpc(Me.Zone, rally.Zone);
        if(warp == null) { nav.Stop(); Status = $"STUCK: don't know the way from {QuestInfo.ZoneName(Me.Zone)} to {QuestInfo.ZoneName(rally.Zone)}"; return; }
        if(Vector3.Distance(Me.Pos, warp.Value.Pos) > 4f) { Travel(warp.Value.Pos, 3f, $"Going to the transport to {QuestInfo.ZoneName(rally.Zone)}"); return; }
        if(Dismount()) return;
        nav.Stop();
        Status = $"Taking the transport to {QuestInfo.ZoneName(rally.Zone)}";
        var npc = Svc.Objects.FirstOrDefault(o => o.BaseId == warp.Value.DataId && o.IsTargetable);
        if(npc != null && EzThrottler.Throttle("Caravan.Interact", 3000))
        {
            Svc.Targets.Target = npc;
            TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)npc.Address, false);
        }
    }

    private void DoObjective(Objective obj, HashSet<uint> group)
    {
        IGameObject? use = null;
        IBattleNpc? kill = null;
        var useDist = float.MaxValue;
        var reach = MathF.Max(obj.Radius, 8f) + 6f;
        foreach(var o in Svc.Objects)
        {
            if(!o.IsTargetable || Vector3.Distance(o.Position, obj.Pos) > reach) continue;
            var icon = ((GameObjectStruct*)o.Address)->NamePlateIconId;
            if(o is IBattleNpc npc && npc.BattleNpcKind == BattleNpcSubKind.Combatant && Combat.Hostile(npc))
            {
                // A quest target to kill: it carries a quest icon over its head.
                if(icon != 0 && !npc.IsDead && (kill == null || npc.EntityId < kill.EntityId)) kill = npc;
                continue;
            }
            if(o.ObjectKind is not (ObjectKind.EventNpc or ObjectKind.EventObj or ObjectKind.BattleNpc or ObjectKind.Aetheryte)) continue;
            // An aetheryte we are already attuned to has nothing left to give the quest.
            if(o.ObjectKind == ObjectKind.Aetheryte && Svc.AetheryteList.Any(a => a.AetheryteId == o.BaseId)) continue;
            var matches = obj.DataId != 0 && o.BaseId == obj.DataId;
            // Only "this is your next step" icons count (they end in 3, 4 or 5). Icons ending in 1 or 2 mean the NPC
            // has some other quest to offer, which is not ours to take.
            var questIcon = icon is (>= 71203 and <= 71205) or (>= 71223 and <= 71225) or (>= 71323 and <= 71325) or (>= 71343 and <= 71345) or 70983;
            if(!matches && !questIcon) continue;
            var d = Vector3.Distance(o.Position, Me.Pos) - (matches ? 1000f : 0f);
            if(d < useDist) { useDist = d; use = o; }
        }

        if(use != null)
        {
            // Big things (aetherytes) cannot be walked into: count from their edge, not their middle.
            var d = Vector3.Distance(use.Position, Me.Pos) - use.HitboxRadius;
            if(d > 3.5f && !(nav.Stuck && d < 8f)) { Travel(use.Position, 2.5f + use.HitboxRadius, $"Walking up to {use.Name}"); return; }
            nav.Stop();
            Status = $"Using {use.Name}";
            if(!obj.Same(lastUsedFor) || lastUsedId != use.GameObjectId) { lastUsedFor = obj; lastUsedId = use.GameObjectId; useCount = 0; }
            if(useCount >= 8) { Status = $"STUCK: used {use.Name} {useCount} times and the quest did not move on"; return; }
            // After a channel ends, give the quest a moment to move on before touching the same thing again.
            if(Environment.TickCount64 - lastCastTick > 2500 && EzThrottler.Throttle("Caravan.Interact", 2000))
            {
                useCount++;
                Svc.Targets.Target = use;
                TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)use.Address, false);
            }
            return;
        }
        if(kill != null)
        {
            // Only pull once the group is together, so nobody fights alone.
            if(Order.Hold && !IsLeader) { nav.Stop(); Status = "Waiting for the group before pulling"; return; }
            combat.Fight(kill, config.BuiltInCombat, group);
            Status = $"Pulling {kill.Name}";
            return;
        }
        var toMarker = Vector3.Distance(Me.Pos, obj.Pos);
        if(toMarker > 2.5f) { Travel(obj.Pos, 1.5f, "Walking to the marker"); return; }
        nav.Stop();
        Status = $"STUCK: at the marker for \"{obj.Name}\" but found nothing to use or fight";
    }

    /// <summary>Gets off the mount if on one. True while still mounted (try again next tick).</summary>
    private bool Dismount()
    {
        if(!Svc.Condition[ConditionFlag.Mounted]) return false;
        nav.Stop();
        Status = "Dismounting";
        if(EzThrottler.Throttle("Caravan.Dismount", 1000))
        {
            var am = ActionManager.Instance();
            if(am->GetActionStatus(ActionType.GeneralAction, 23) == 0) am->UseAction(ActionType.GeneralAction, 23);
        }
        return true;
    }

    // ---- inside a duty ----
    /// <summary>
    /// No hand-written routes: the tank (or first member) works forward by going to the nearest enemy, and when
    /// nothing is left to fight, the nearest thing that can be used (doors, switches, coffers, the exit).
    /// Everyone else stays on the point and fights what it fights. Boss mechanics are not dodged.
    /// </summary>
    private void DutyAct(List<MemberState> party)
    {
        var now = Environment.TickCount64;
        if(dutyDoneTick != 0)
        {
            nav.Stop();
            Status = "Duty complete, leaving";
            if(now - dutyDoneTick > 6000 && EzThrottler.Throttle("Caravan.LeaveDuty", 5000)) EventFramework.LeaveCurrentContent();
            return;
        }
        if(!nav.Ready) { Status = "Waiting for vnavmesh to load this duty"; return; }

        var here = party.Where(m => m == Me || m.Zone == Me.Zone).ToList();
        var ids = here.Select(m => m.EntityId).ToHashSet();
        var enemy = Combat.FindEnemy(ids);
        var dodging = config.DodgeAttacks && dodge.Tick(enemy?.Position);
        if(enemy != null)
        {
            combat.Fight(enemy, config.BuiltInCombat, ids, !dodging);
            Status = dodging ? $"Dodging {dodge.Reason}" : $"Fighting {enemy.Name}";
            return;
        }
        if(dodging) { Status = $"Dodging {dodge.Reason}"; return; }
        if(config.BuiltInCombat && combat.Upkeep(ids)) { Status = "Healing"; return; }

        var point = here.Where(m => m.Role == 0).OrderBy(m => m.Cid).FirstOrDefault() ?? here.OrderBy(m => m.Cid).First();
        if(point != Me) { Follow(point); return; }

        var waitFor = here.FirstOrDefault(m => m != Me && (m.Dead || m.Busy || m.HpPct < 60 || Vector3.Distance(m.Pos, Me.Pos) > 20f));
        if(waitFor != null) { nav.Stop(); Status = $"Waiting for {waitFor.Name}"; return; }

        IGameObject? next = null;
        var best = float.MaxValue;
        foreach(var o in Svc.Objects)
        {
            if(!o.IsTargetable) continue;
            float score;
            if(o is IBattleNpc n && n.BattleNpcKind == BattleNpcSubKind.Combatant && !n.IsDead && n.CurrentHp > 0 && Combat.Hostile(n)) score = Vector3.Distance(o.Position, Me.Pos);
            else if(o.ObjectKind is ObjectKind.EventObj or ObjectKind.Treasure && dutyTries.GetValueOrDefault(o.GameObjectId) < 3) score = Vector3.Distance(o.Position, Me.Pos) + 15f;
            else continue;
            if(score < best) { best = score; next = o; }
        }
        if(next == null) { nav.Stop(); Status = "STUCK: nothing left to fight or use nearby in this duty"; return; }
        if(next is IBattleNpc target) { combat.Fight(target, config.BuiltInCombat, ids); Status = $"Pulling {target.Name}"; return; }
        if(Vector3.Distance(next.Position, Me.Pos) > 3f) { Travel(next.Position, 2f, $"Going to {next.Name}"); return; }
        nav.Stop();
        Status = $"Using {next.Name}";
        if(EzThrottler.Throttle("Caravan.Interact", 2500))
        {
            dutyTries[next.GameObjectId] = dutyTries.GetValueOrDefault(next.GameObjectId) + 1;
            Svc.Targets.Target = next;
            TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)next.Address, false);
        }
    }

    public void Dispose()
    {
        Svc.DutyState.DutyCompleted -= OnDutyCompleted;
        Svc.ClientState.TerritoryChanged -= OnTerritoryChanged;
        nav.Stop();
        Frugal.Release(config);
        link.Dispose();
    }
}

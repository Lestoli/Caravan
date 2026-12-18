using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Config;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Caravan.Game;

/// <summary>
/// Makes the clients that are not the main window cheap to run: a frame rate cap, the lowest graphics settings,
/// fewer characters drawn, a lower CPU priority and (optionally) their own CPU cores. The main client is left alone.
/// </summary>
public static class Frugal
{
    // ---- frame rate cap ----

    /// <summary>Frames per second this client is held to. 0 = no cap.</summary>
    public static int FpsCap;
    /// <summary>Hold to the cap even while this is the window being clicked in (the main client).</summary>
    public static bool CapWhenFocused;
    private static long lastFrame;

    /// <summary>
    /// Called once per frame. Sleeps away the rest of the frame when this client is running faster than its cap,
    /// which is what actually frees the CPU and graphics card for the other clients. The window the user is
    /// working in is never slowed.
    /// </summary>
    public static void LimitFrame()
    {
        var cap = FpsCap;
        if(cap <= 0 || (!CapWhenFocused && Screens.Focused)) { lastFrame = 0; return; }
        var frame = Stopwatch.Frequency / cap;
        if(lastFrame != 0)
        {
            var wait = lastFrame + frame - Stopwatch.GetTimestamp();
            if(wait > 0)
            {
                var ms = (int)(wait * 1000 / Stopwatch.Frequency);
                if(ms > 0) Thread.Sleep(Math.Min(ms, 250));
            }
        }
        lastFrame = Stopwatch.GetTimestamp();
    }

    // ---- graphics ----

    private const int Lowest = -1;   // use the setting's smallest value
    private const int Highest = -2;  // use the setting's largest value
    private const string ObjectLimit = "DisplayObjectLimitType";

    /// <summary>
    /// Game settings by name (looked up at run time, so a setting the game renames is skipped instead of breaking
    /// the build) and the value that costs the least.
    /// </summary>
    private static readonly (string Name, int Value)[] Managed =
    {
        ("GraphicsRezoScale", Lowest),          // 3D resolution scaling
        ("AntiAliasing_DX11", 0),
        ("TextureAnisotropicQuality_DX11", 0),
        ("SSAO_DX11", 0),
        ("Glare_DX11", 0),
        ("GlareRepresentation_DX11", 0),
        ("DistortionWater_DX11", 0),
        ("DepthOfField_DX11", 0),
        ("RadialBlur_DX11", 0),
        ("Vignetting_DX11", 0),
        ("GrassQuality_DX11", 0),
        ("GrassEnableDynamicInterference", 0),
        ("TranslucentQuality_DX11", 0),
        ("ReflectionType_DX11", 0),
        ("WaterWet_DX11", 0),
        ("ParallaxOcclusion_DX11", 0),
        ("Tessellation_DX11", 0),
        ("ShadowSoftShadowType_DX11", 0),
        ("ShadowTextureSizeType_DX11", 0),
        ("ShadowCascadeCountType_DX11", 0),
        ("ShadowVisibilityTypeSelf_DX11", 0),
        ("ShadowVisibilityTypeParty_DX11", 0),
        ("ShadowVisibilityTypeOther_DX11", 0),
        ("ShadowVisibilityTypeEnemy_DX11", 0),
        ("PhysicsTypeSelf_DX11", 0),
        ("PhysicsTypeParty_DX11", 0),
        ("PhysicsTypeOther_DX11", 0),
        ("PhysicsTypeEnemy_DX11", 0),
        ("LodType_DX11", 1),                    // low-detail models in the distance: on
        ("ShadowLOD_DX11", 1),                  // low-detail models for shadows: on
        ("OcclusionCulling_DX11", 1),           // do not draw what is hidden: on
        (ObjectLimit, Highest),                 // character and object quantity: the highest value is "Minimum"
    };

    /// <summary>
    /// Sets this client's graphics to the lowest (<paramref name="low"/>) or back to what they normally are.
    /// The first time it runs with an option switched on, every client writes down its current values as its
    /// normal look. That matters because all clients share one FFXIV.cfg: whichever client closes last saves its
    /// settings for everyone, so the main client puts its normal look back when it next starts.
    /// </summary>
    public static void ApplyGraphics(Configuration config, bool low)
    {
        var managing = config.LowGraphics || config.FewObjects;
        if(!managing && config.NormalGraphics.Count == 0) return;
        foreach(var (name, value) in Managed)
        {
            if(!Enum.TryParse<SystemConfigOption>(name, out var option)) continue;
            try
            {
                if(!Svc.GameConfig.TryGet(option, out uint current)) continue;
                if(managing && !config.NormalGraphics.ContainsKey(name)) config.NormalGraphics[name] = current;
                var wanted = low && (name == ObjectLimit ? config.FewObjects : config.LowGraphics);
                uint target;
                if(wanted) target = Cheapest(option, value, current);
                else if(config.NormalGraphics.TryGetValue(name, out var normal)) target = normal;
                else continue;
                if(target != current) Svc.GameConfig.Set(option, target);
            }
            catch(Exception ex) { Svc.Log.Warning($"Caravan: could not change the graphics setting {name}: {ex.Message}"); }
        }
        // Everything is back to normal and nothing is switched on any more: stop keeping track.
        if(!managing) config.NormalGraphics.Clear();
    }

    /// <summary>Forget the saved normal look and take this client's graphics as they are right now instead.</summary>
    public static void RememberGraphics(Configuration config)
    {
        config.NormalGraphics.Clear();
        foreach(var (name, _) in Managed)
        {
            if(!Enum.TryParse<SystemConfigOption>(name, out var option)) continue;
            try { if(Svc.GameConfig.TryGet(option, out uint current)) config.NormalGraphics[name] = current; }
            catch { }
        }
    }

    private static uint Cheapest(SystemConfigOption option, int value, uint current)
    {
        uint min = 0, max = uint.MaxValue;
        var known = Svc.GameConfig.TryGet(option, out UIntConfigProperties? range) && range != null;
        if(known) { min = range!.Minimum; max = range.Maximum; }
        if(value == Lowest) return known ? min : current;
        if(value == Highest) return known ? max : current;
        var v = (uint)value;
        return v < min ? min : v > max ? max : v;
    }

    // ---- processor ----

    /// <summary>
    /// Below-normal priority means the main client and the rest of the PC always get the processor first.
    /// Separate cores stop the background clients from all piling onto the same ones. <paramref name="index"/>
    /// is this client's place among the background clients, so each gets a different set.
    /// </summary>
    public static void ApplyProcess(Configuration config, bool low, int index)
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            if(config.LowPriority || config.TouchedPriority)
            {
                me.PriorityClass = config.LowPriority && low ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
                config.TouchedPriority = config.LowPriority;
            }
            if(config.PinCores || config.TouchedCores)
            {
                var cores = Environment.ProcessorCount;
                if(cores > 1 && cores <= 64)
                {
                    var mask = cores == 64 ? ulong.MaxValue : (1UL << cores) - 1;
                    if(config.PinCores && low)
                    {
                        var each = Math.Clamp(config.CoresEach, 1, cores);
                        mask = 0;
                        // Counted from the last core backwards; the game's main client tends to sit on the first ones.
                        for(var i = 0; i < each; i++) mask |= 1UL << (cores - 1 - (Math.Max(0, index) * each + i) % cores);
                    }
                    me.ProcessorAffinity = unchecked((nint)(long)mask);
                }
                config.TouchedCores = config.PinCores;
            }
        }
        catch(Exception ex) { Svc.Log.Warning($"Caravan: could not change processor priority or cores: {ex.Message}"); }
    }

    // ---- the game's interface ----

    /// <summary>What the main client keeps on screen: the quest list and the Main Scenario guide.</summary>
    private static readonly string[] KeepOnMain = { "_ToDoList", "ScenarioTree" };
    /// <summary>Never touched: the black fades and the loading screen.</summary>
    private static readonly string[] NeverHide = { "FadeMiddle", "FadeBack", "NowLoading" };
    private static readonly HashSet<nint> keep = new();
    private static readonly HashSet<nint> hidden = new();
    private static bool hidWhole, watching;
    private static long keepTick, hideTick;

    /// <summary>
    /// Called every frame. Mode 0 shows the interface as normal. Mode 1 (background clients) switches the whole
    /// interface off, chat included, the same way the game's own hide-interface key does. Mode 2 (main client)
    /// hides every game window except the quest list and the Main Scenario guide. Windows are only hidden from
    /// view: they still exist, so quest dialogue is still answered.
    /// </summary>
    public static unsafe void Interface(int mode)
    {
        var module = RaptureAtkModule.Instance();
        if(module == null) return;
        if(!Svc.ClientState.IsLoggedIn) mode = 0;

        if(mode == 1)
        {
            // At most once a second: if something keeps bringing the interface back, do not fight it every frame.
            // Never during a conversation, cutscene or loading screen: switching the interface off there can
            // close the conversation, and the character then starts it again, over and over.
            var tick = Environment.TickCount64;
            if(InEvent) hideTick = tick;
            else if(module->IsUiVisible && tick - hideTick > 1000) { hideTick = tick; module->IsUiVisible = false; hidWhole = true; }
        }
        else if(hidWhole)
        {
            hidWhole = false;
            if(!module->IsUiVisible) module->IsUiVisible = true;
        }

        if(mode == 2)
        {
            var now = Environment.TickCount64;
            if(now - keepTick > 500) { keepTick = now; RefreshKeep(); }
            if(!watching) { Svc.AddonLifecycle.RegisterListener(AddonEvent.PreDraw, OnPreDraw); watching = true; }
        }
        else if(watching || hidden.Count > 0) ShowWindows();
    }

    private static bool InEvent =>
        Svc.Condition[ConditionFlag.OccupiedInQuestEvent] || Svc.Condition[ConditionFlag.OccupiedInEvent] || Svc.Condition[ConditionFlag.Occupied]
        || Svc.Condition[ConditionFlag.Occupied33] || Svc.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Svc.Condition[ConditionFlag.WatchingCutscene]
        || Svc.Condition[ConditionFlag.WatchingCutscene78] || Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51];

    /// <summary>Looks up the windows that stay on screen. They come and go, so this runs twice a second.</summary>
    private static unsafe void RefreshKeep()
    {
        keep.Clear();
        foreach(var name in KeepOnMain) Find(name);
        foreach(var name in NeverHide) Find(name);
        // One of them was hidden before it was recognised: bring it back.
        foreach(var address in keep)
        {
            if(!hidden.Remove(address)) continue;
            var unit = (AtkUnitBase*)address;
            if(unit->RootNode != null) unit->RootNode->ToggleVisibility(true);
        }

        static void Find(string name)
        {
            var address = Svc.GameGui.GetAddonByName(name, 1).Address;
            if(address != nint.Zero) keep.Add(address);
        }
    }

    /// <summary>Runs just before each game window is drawn, so a window the game shows again is hidden again without a flicker.</summary>
    private static unsafe void OnPreDraw(AddonEvent type, AddonArgs args)
    {
        var address = args.Addon.Address;
        if(address == nint.Zero || keep.Contains(address)) return;
        var unit = (AtkUnitBase*)address;
        if(unit->RootNode == null || !unit->RootNode->IsVisible()) return;
        unit->RootNode->ToggleVisibility(false);
        hidden.Add(address);
    }

    /// <summary>Puts back every window this hid.</summary>
    private static unsafe void ShowWindows()
    {
        if(watching) { Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreDraw, OnPreDraw); watching = false; }
        if(hidden.Count == 0) return;
        var manager = RaptureAtkUnitManager.Instance();
        if(manager != null)
        {
            // Only windows that are still open: a remembered address may belong to one that has closed since.
            var list = &manager->AtkUnitManager.AllLoadedUnitsList;
            for(var i = 0; i < list->Count; i++)
            {
                var unit = list->Entries[i].Value;
                if(unit != null && hidden.Contains((nint)unit) && unit->RootNode != null) unit->RootNode->ToggleVisibility(true);
            }
        }
        hidden.Clear();
    }

    /// <summary>Plugin is unloading: stop slowing this client down and show its interface again. Graphics are left as they are.</summary>
    public static unsafe void Release(Configuration config)
    {
        FpsCap = 0;
        try
        {
            ShowWindows();
            var module = RaptureAtkModule.Instance();
            if(hidWhole && module != null && !module->IsUiVisible) module->IsUiVisible = true;
            hidWhole = false;
        }
        catch { }
        try
        {
            using var me = Process.GetCurrentProcess();
            if(config.TouchedPriority) me.PriorityClass = ProcessPriorityClass.Normal;
            var cores = Environment.ProcessorCount;
            if(config.TouchedCores && cores > 1 && cores <= 64)
                me.ProcessorAffinity = unchecked((nint)(long)(cores == 64 ? ulong.MaxValue : (1UL << cores) - 1));
        }
        catch { }
    }
}

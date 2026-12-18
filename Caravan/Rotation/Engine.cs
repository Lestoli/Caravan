using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Game;
using Dalamud.Game.ClientState.JobGauge.Types;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaStatus = Lumina.Excel.Sheets.Status;

namespace Rotation;

/// <summary>
/// Plays a job from a priority list written as plain text, one line per button:
///
///     Action Name | condition & condition
///
/// Every tick the list is read top to bottom and the first line whose conditions hold and whose button the game
/// says can be pressed right now is pressed. Abilities are woven between GCDs; the GCD is kept rolling.
/// Upgrades are automatic (write "Stone", get Glare). A file in the rotations folder replaces the built-in list
/// for that job. This file has no ties to Caravan so the raid plugin can use the same engine.
///
/// Conditions: lit | aoe N | near N | still | targeted | no pet | astral | umbral | combat > N
///   hp &lt; N | hp > N | mp &lt; N | mp > N | target hp &lt; N | target hp > N
///   self has X | self lacks X [secs] | target has X | target lacks X [secs]      (X may be "A/B/C")
///   ally hp &lt; N | ally lacks X | allies N hp &lt; M | dead ally
/// </summary>
public sealed unsafe class Engine
{
    private sealed class Ctx
    {
        public IPlayerCharacter Me = null!;
        public IBattleChara? Enemy;
        public IBattleChara? Ally;          // chosen by an "ally ..." condition; the button is used on them
        public List<IBattleChara> Allies = new();
        public bool Moving;
        public float CombatSeconds;
        public uint ActionId;
        public int Near, Aoe;
    }

    private sealed class Rule
    {
        public string Text = "";
        public uint ActionId;
        public bool Ogcd, Hostile;
        public bool Upkeep;                 // worth checking out of combat too (heals, raises, pets, stances)
        public List<Func<Ctx, bool>> When = new();
    }

    private static readonly Dictionary<string, string> ClassToJob = new()
    {
        ["GLA"] = "PLD", ["MRD"] = "WAR", ["CNJ"] = "WHM", ["THM"] = "BLM", ["ARC"] = "BRD", ["LNC"] = "DRG", ["PGL"] = "MNK", ["ROG"] = "NIN", ["ACN"] = "SMN",
    };

    private readonly string folder;
    private readonly Dictionary<uint, List<Rule>?> cache = new();
    private long combatStart;

    /// <summary>Lines that could not be understood, for the window.</summary>
    public readonly List<string> Errors = new();
    public string LastUsed { get; private set; } = "";
    public string Folder => folder;

    public Engine(string folder) => this.folder = folder;

    public void Reload() { cache.Clear(); Errors.Clear(); }

    /// <summary>Writes the built-in lists into the rotations folder (never overwrites) so they can be edited.</summary>
    public void ExportDefaults()
    {
        Directory.CreateDirectory(folder);
        foreach(var (job, text) in Defaults.Jobs)
        {
            var path = Path.Combine(folder, job + ".txt");
            if(!File.Exists(path)) File.WriteAllText(path, text.Trim() + "\n");
        }
    }

    public bool Has(uint job) => Rules(job) != null;

    private static string JobKey(uint job)
    {
        var abbr = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>(ClientLanguage.English).TryGetRow(job, out var row) ? row.Abbreviation.ExtractText() : "";
        return ClassToJob.GetValueOrDefault(abbr, abbr);
    }

    private List<Rule>? Rules(uint job)
    {
        if(cache.TryGetValue(job, out var rules)) return rules;
        var key = JobKey(job);
        string? text = null;
        var path = Path.Combine(folder, key + ".txt");
        try { if(File.Exists(path)) text = File.ReadAllText(path); } catch(Exception ex) { Errors.Add($"{key}: {ex.Message}"); }
        text ??= Defaults.Jobs.GetValueOrDefault(key);
        rules = text == null ? null : Parse(key, job, text);
        cache[job] = rules;
        return rules;
    }

    // ---------------------------------------------------------------- running

    /// <summary>Press the next button. <paramref name="enemy"/> null = out of combat (heals and upkeep only). True if something was used.</summary>
    public bool Tick(IBattleChara? enemy, HashSet<uint> allyEntityIds, bool moving)
    {
        var me = Player.Object;
        if(me == null) return false;
        var rules = Rules(me.ClassJob.RowId);
        if(rules == null) return false;

        var am = ActionManager.Instance();
        if(am->AnimationLock > 0.1f) return false;
        if(me.IsCasting && me.TotalCastTime - me.CurrentCastTime > 0.4f) return false;
        var group = am->GetRecastGroupDetail(57);
        var gcdLeft = group != null && group->IsActive ? group->Total - group->Elapsed : 0f;

        var now = Environment.TickCount64;
        if(enemy == null) combatStart = 0;
        else if(combatStart == 0) combatStart = now;

        var ctx = new Ctx { Me = me, Enemy = enemy, Moving = moving, CombatSeconds = combatStart == 0 ? 0 : (now - combatStart) / 1000f };
        foreach(var o in Svc.Objects)
        {
            if(o is not IBattleChara c) continue;
            if(c.ObjectKind == ObjectKind.Pc && allyEntityIds.Contains(c.EntityId) && Vector3.Distance(c.Position, me.Position) < 30f) ctx.Allies.Add(c);
            else if(enemy != null && c is IBattleNpc n && !n.IsDead && n.IsTargetable && n.CurrentHp > 0 && (n.EntityId == enemy.EntityId || (uint)n.TargetObjectId != 0xE0000000)
                && ActionManager.CanUseActionOnTarget(7, (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)n.Address))
            {
                if(Vector3.Distance(n.Position, me.Position) < 5f + n.HitboxRadius) ctx.Near++;
                if(Vector3.Distance(n.Position, enemy.Position) < 5f + n.HitboxRadius) ctx.Aoe++;
            }
        }

        var swift = me.StatusList.Any(s => s.StatusId == 167);
        foreach(var rule in rules)
        {
            if(enemy == null && (rule.Hostile || !rule.Upkeep)) continue;
            if(rule.Ogcd ? !(gcdLeft > 0.65f || (gcdLeft <= 0f && enemy == null)) : gcdLeft > 0.45f) continue;
            ctx.Ally = null;
            ctx.ActionId = rule.ActionId;
            var ok = true;
            foreach(var w in rule.When) if(!w(ctx)) { ok = false; break; }
            if(!ok) continue;

            var id = am->GetAdjustedActionId(rule.ActionId);
            if(moving && !swift && ActionManager.GetAdjustedCastTime(ActionType.Action, id) > 0) continue;
            var target = rule.Hostile ? enemy!.GameObjectId : ctx.Ally?.GameObjectId ?? me.GameObjectId;
            if(am->GetActionStatus(ActionType.Action, id, target) != 0) continue;
            if(!am->UseAction(ActionType.Action, id, target)) continue;
            LastUsed = rule.Text;
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- reading the text

    private List<Rule> Parse(string key, uint job, string text)
    {
        var rules = new List<Rule>();
        foreach(var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if(line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split('|', 2);
            var name = parts[0].Trim();
            if(FindAction(name, job) is not { } action) { Errors.Add($"{key}: no action called \"{name}\""); continue; }
            var rule = new Rule { Text = name, ActionId = action.RowId, Ogcd = action.ActionCategory.RowId == 4, Hostile = action.CanTargetHostile };
            var good = true;
            if(parts.Length > 1)
                foreach(var c in parts[1].Split('&'))
                {
                    var cond = c.Trim();
                    if(cond.Length == 0) continue;
                    var f = Condition(cond);
                    if(f == null) { Errors.Add($"{key}: \"{name}\": don't understand \"{cond}\""); good = false; break; }
                    rule.When.Add(f);
                    var lc = cond.ToLowerInvariant();
                    if(lc.StartsWith("ally") || lc.StartsWith("allies") || lc is "dead ally" or "no pet" or "astral" or "umbral" || lc.StartsWith("self lacks") || lc.StartsWith("hp <") || lc.StartsWith("mp ")) rule.Upkeep = true;
                }
            if(good) rules.Add(rule);
        }
        return rules;
    }

    private static LuminaAction? FindAction(string name, uint job)
    {
        var parent = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().TryGetRow(job, out var j) ? j.ClassJobParent.RowId : 0;
        LuminaAction? best = null;
        var bestScore = -1;
        foreach(var a in Svc.Data.GetExcelSheet<LuminaAction>(ClientLanguage.English))
        {
            if(a.IsPvP || !a.IsPlayerAction && !a.IsRoleAction) continue;
            if(!a.Name.ExtractText().Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            var owner = a.ClassJob.RowId;
            var score = owner == job ? 3 : owner == parent && parent != 0 ? 2 : a.IsRoleAction ? 1 : 0;
            if(score > bestScore) { bestScore = score; best = a; }
        }
        return best;
    }

    private static HashSet<uint> Statuses(string names)
    {
        var wanted = names.Split('/').Select(n => n.Trim()).Where(n => n.Length > 0).ToList();
        var ids = new HashSet<uint>();
        foreach(var s in Svc.Data.GetExcelSheet<LuminaStatus>(ClientLanguage.English))
            if(wanted.Any(w => s.Name.ExtractText().Equals(w, StringComparison.OrdinalIgnoreCase))) ids.Add(s.RowId);
        return ids;
    }

    /// <summary>Has one of the statuses with more than <paramref name="seconds"/> left. Statuses without a timer always count.</summary>
    private static bool HasStatus(IBattleChara? c, HashSet<uint> ids, float seconds, uint fromEntity)
    {
        if(c == null) return false;
        foreach(var s in c.StatusList)
        {
            if(!ids.Contains(s.StatusId)) continue;
            if(fromEntity != 0 && s.SourceId != fromEntity) continue;
            if(s.RemainingTime <= 0 || s.RemainingTime > seconds) return true;
        }
        return false;
    }

    private static float Pct(IBattleChara c) => c.MaxHp == 0 ? 100f : c.CurrentHp * 100f / c.MaxHp;

    private static Func<Ctx, bool>? Condition(string cond)
    {
        var w = cond.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lower = cond.ToLowerInvariant();
        float Num(int i) => i < w.Length && float.TryParse(w[i], System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : float.NaN;
        // "<subject> has/lacks Name Of Status [seconds]"
        (HashSet<uint> Ids, float Secs)? StatusArg(int from)
        {
            var words = w.Skip(from).ToList();
            var secs = 0f;
            if(words.Count > 1 && float.TryParse(words[^1], System.Globalization.CultureInfo.InvariantCulture, out var s)) { secs = s; words.RemoveAt(words.Count - 1); }
            var ids = Statuses(string.Join(' ', words));
            return ids.Count == 0 ? null : (ids, secs);
        }

        switch(lower)
        {
            case "lit": return c => ActionManager.Instance()->IsActionHighlighted(ActionType.Action, c.ActionId);
            case "still": return c => !c.Moving;
            case "targeted": return c => c.Enemy != null && (uint)c.Enemy.TargetObjectId == c.Me.EntityId;
            case "no pet": return _ => Svc.Buddies.PetBuddy == null;
            case "astral": return _ => Svc.Gauges.Get<BLMGauge>().InAstralFire;
            case "umbral": return _ => Svc.Gauges.Get<BLMGauge>().InUmbralIce;
            case "dead ally":
                var raise = Statuses("Raise");
                return c => (c.Ally = c.Allies.FirstOrDefault(a => a.IsDead && !HasStatus(a, raise, 0, 0))) != null;
        }
        if(w.Length == 2 && w[0] == "aoe" && !float.IsNaN(Num(1))) { var n = Num(1); return c => c.Aoe >= n; }
        if(w.Length == 2 && w[0] == "near" && !float.IsNaN(Num(1))) { var n = Num(1); return c => c.Near >= n; }
        if(w.Length == 3 && w[1] is "<" or ">" && !float.IsNaN(Num(2)))
        {
            var n = Num(2);
            var less = w[1] == "<";
            switch(w[0].ToLowerInvariant())
            {
                case "hp": return c => less ? Pct(c.Me) < n : Pct(c.Me) > n;
                case "mp": return c => { var p = c.Me.MaxMp == 0 ? 100f : c.Me.CurrentMp * 100f / c.Me.MaxMp; return less ? p < n : p > n; };
                case "combat": return c => less ? c.CombatSeconds < n : c.CombatSeconds > n;
            }
        }
        if(w.Length == 4 && w[1] == "hp" && w[2] is "<" or ">" && !float.IsNaN(Num(3)))
        {
            var n = Num(3);
            var less = w[2] == "<";
            if(lower.StartsWith("target ")) return c => c.Enemy != null && (less ? Pct(c.Enemy) < n : Pct(c.Enemy) > n);
            if(lower.StartsWith("ally ") && less)
                return c => (c.Ally = c.Allies.Where(a => !a.IsDead && Pct(a) < n).OrderBy(Pct).FirstOrDefault()) != null;
        }
        if(w.Length == 5 && w[0] == "allies" && w[2] == "hp" && w[3] == "<" && !float.IsNaN(Num(1)) && !float.IsNaN(Num(4)))
        {
            var count = Num(1);
            var n = Num(4);
            return c => c.Allies.Count(a => !a.IsDead && Pct(a) < n && Vector3.Distance(a.Position, c.Me.Position) < 15f) >= count;
        }
        if(w.Length >= 3 && w[1] is "has" or "lacks" && StatusArg(2) is { } st)
        {
            var has = w[1] == "has";
            switch(w[0].ToLowerInvariant())
            {
                case "self": return c => HasStatus(c.Me, st.Ids, st.Secs, 0) == has;
                case "target": return c => HasStatus(c.Enemy, st.Ids, st.Secs, c.Me.EntityId) == has;
                case "ally": return c => c.Ally != null && HasStatus(c.Ally, st.Ids, st.Secs, 0) == has;
            }
        }
        return null;
    }
}

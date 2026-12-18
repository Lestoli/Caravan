using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Ipc;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace Caravan.Game;

/// <summary>
/// Gets out of enemy area attacks. Every enemy cast is looked up in the game's own action data for its shape
/// (circle, cone, line, donut) and size; if we are standing in one, we walk to the nearest spot that is outside
/// all of them, preferring spots that keep us near where we want to be. Attacks that cover everything are left alone.
///
/// Cone angles and donut holes are not in the action data itself. They come from the name of the floor marker
/// (the "omen" VFX) the attack uses, which encodes them: "gl_fan090_1bf" is a 90 degree cone, and
/// "gl_sircle_2010bf" is a donut 20 wide with a safe hole of 10.
/// </summary>
public sealed unsafe class Dodge
{
    private enum Shape { Circle, Cone, Rect, Donut }
    private readonly record struct Zone(Shape Shape, Vector3 Origin, float Dir, float Range, float HalfWidth, string Name)
    {
        public bool Contains(Vector3 p, float margin)
        {
            var dx = p.X - Origin.X;
            var dz = p.Z - Origin.Z;
            var dist = MathF.Sqrt(dx * dx + dz * dz);
            switch(Shape)
            {
                case Shape.Circle: return dist < Range + margin;
                case Shape.Donut: return dist > HalfWidth - margin && dist < Range + margin; // HalfWidth = radius of the safe hole
                case Shape.Cone:
                    if(dist > Range + margin) return false;
                    if(dist < 1.5f) return true;
                    var diff = MathF.Abs(MathF.IEEERemainder(MathF.Atan2(dx, dz) - Dir, MathF.Tau));
                    return diff < HalfWidth + margin / MathF.Max(dist, 1f);
                default:
                    // Along and across the facing direction.
                    var fx = MathF.Sin(Dir);
                    var fz = MathF.Cos(Dir);
                    var along = dx * fx + dz * fz;
                    var across = MathF.Abs(dx * fz - dz * fx);
                    return along > -margin && along < Range + margin && across < HalfWidth + margin;
            }
        }
    }

    private readonly ICallGateSubscriber<List<Vector3>, bool, object> moveTo = Svc.PluginInterface.GetIpcSubscriber<List<Vector3>, bool, object>("vnavmesh.Path.MoveTo");
    private readonly ICallGateSubscriber<object> stop = Svc.PluginInterface.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> nearest = Svc.PluginInterface.GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint");
    private readonly List<Zone> zones = new();
    private static readonly Dictionary<uint, (float ConeDegrees, float DonutOuter, float DonutInner)> omenCache = new();

    /// <summary>What the attack's floor marker file name says about its shape. Zeroes when it says nothing.</summary>
    private static (float ConeDegrees, float DonutOuter, float DonutInner) Omen(LuminaAction action)
    {
        if(omenCache.TryGetValue(action.RowId, out var cached)) return cached;
        var path = action.Omen.ValueNullable?.Path.ExtractText() ?? "";
        float cone = 0, outer = 0, inner = 0;

        // "...fan090..." : cone angle. Two-digit numbers under 20 are just variant numbers, not angles.
        var f = path.IndexOf("fan", StringComparison.Ordinal);
        if(f >= 0)
        {
            var digits = 0;
            while(digits < 3 && f + 3 + digits < path.Length && char.IsAsciiDigit(path[f + 3 + digits])) digits++;
            if(digits >= 2 && int.TryParse(path.AsSpan(f + 3, digits), out var deg) && deg <= 360 && (digits == 3 ? deg >= 10 : deg >= 20)) cone = deg;
        }

        // "...sircle_2010...", "...donut3016...", "...dnt_6005...", "...don3010..." : outer radius then hole radius.
        foreach(var key in new[] { "sircle", "sicle", "donut", "dnt", "don", "circle" })
        {
            var d = path.IndexOf(key, StringComparison.Ordinal);
            if(d < 0) continue;
            var at = d + key.Length;
            if(at < path.Length && path[at] == '_') at++;
            if(at + 4 <= path.Length && int.TryParse(path.AsSpan(at, 4), out var both) && path.AsSpan(at, 4).IndexOfAnyExceptInRange('0', '9') < 0)
            {
                var o = both / 100;
                var i = both % 100;
                if(o > 0 && i > 0 && i < o) { outer = o; inner = i; }
            }
            break;
        }
        return omenCache[action.RowId] = (cone, outer, inner);
    }
    private Vector3 goal;
    private long lastMove;

    public bool Active { get; private set; }
    public string Reason { get; private set; } = "";

    /// <summary>
    /// Call every tick. Returns true while we are getting out of something (the caller must not give other
    /// movement orders then). <paramref name="anchor"/> is where we would like to stay close to, e.g. our target.
    /// </summary>
    public bool Tick(Vector3? anchor)
    {
        Collect();
        var me = Player.Position;
        var inside = false;
        foreach(var z in zones) if(z.Contains(me, 0.5f)) { inside = true; Reason = z.Name; break; }
        if(!inside)
        {
            // Stay put until the attacks we stepped out of have gone off, so we do not walk straight back in.
            if(Active && zones.Count == 0) { Active = false; try { stop.InvokeAction(); } catch { } }
            // While they are still going off, hold the safe spot if where we want to be is inside one.
            return Active && zones.Count > 0 && (Vector3.Distance(me, goal) > 0.7f || (anchor != null && InAny(anchor.Value)));
        }

        var now = Environment.TickCount64;
        if(Active && now - lastMove < 400 && !InAny(goal)) return true;

        // Look outwards in rings for the closest safe spot that is on walkable ground.
        Vector3? best = null;
        var bestCost = float.MaxValue;
        // A donut's safe hole can be too small for the rings to land in, so try it directly.
        foreach(var z in zones)
        {
            if(z.Shape != Shape.Donut) continue;
            var toMe = me - z.Origin;
            toMe.Y = 0;
            var spot = z.Origin + (toMe.Length() > 0.1f ? Vector3.Normalize(toMe) * MathF.Max(z.HalfWidth - 2.5f, 0f) : Vector3.Zero);
            if(InAny(spot)) continue;
            var cost = Vector3.Distance(me, spot);
            if(cost < bestCost) { best = spot; bestCost = cost; }
        }
        for(var r = 2f; r <= 24f && (best == null || r < bestCost); r += 2f)
            for(var i = 0; i < 16; i++)
            {
                var a = i * MathF.Tau / 16f;
                var p = new Vector3(me.X + MathF.Sin(a) * r, me.Y, me.Z + MathF.Cos(a) * r);
                if(InAny(p)) continue;
                var cost = r + (anchor != null ? MathF.Max(0f, Vector3.Distance(p, anchor.Value) - 3f) * 0.3f : 0f);
                if(cost >= bestCost) continue;
                Vector3? floor;
                try { floor = nearest.InvokeFunc(p, 1f, 3f); } catch { floor = p; }
                if(floor == null) continue;
                best = floor;
                bestCost = cost;
            }
        if(best == null) return false; // nowhere to go: it hits everything

        goal = best.Value;
        lastMove = now;
        Active = true;
        try { moveTo.InvokeAction(new List<Vector3> { goal }, false); } catch { }
        return true;
    }

    private bool InAny(Vector3 p)
    {
        foreach(var z in zones) if(z.Contains(p, 1.5f)) return true;
        return false;
    }

    private void Collect()
    {
        zones.Clear();
        var sheet = Svc.Data.GetExcelSheet<LuminaAction>();
        foreach(var o in Svc.Objects)
        {
            if(o is not IBattleNpc npc || npc.BattleNpcKind != BattleNpcSubKind.Combatant || !npc.IsCasting || npc.IsDead) continue;
            if(!ActionManager.CanUseActionOnTarget(7, (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.Address)) continue;
            if(!sheet.TryGetRow(npc.CastActionId, out var action) || action.EffectRange <= 0 || action.EffectRange >= 40) continue;

            var name = action.Name.ExtractText();
            var reach = action.EffectRange;
            var body = npc.HitboxRadius;
            // Where it lands: on the cast's target if it has one, else on the spot it was aimed at, else on the caster.
            var at = npc.Position;
            var target = Svc.Objects.SearchById(npc.CastTargetObjectId);
            var info = ((BattleChara*)npc.Address)->GetCastInfo();
            if(target != null && target.GameObjectId != npc.GameObjectId) at = target.Position;
            else if(info != null && info->TargetLocation != default) at = info->TargetLocation;

            switch(action.CastType)
            {
                case 2 or 7: zones.Add(new Zone(Shape.Circle, at, 0, reach, 0, name)); break;
                case 5: zones.Add(new Zone(Shape.Circle, npc.Position, 0, reach + body, 0, name)); break;
                case 3 or 13:
                    // Angle from the floor marker; attacks without one get 120 degrees, the most common size.
                    var degrees = Omen(action).ConeDegrees is > 0 and var known ? known : 120f;
                    if(degrees >= 360f) zones.Add(new Zone(Shape.Circle, npc.Position, 0, reach + body, 0, name));
                    else zones.Add(new Zone(Shape.Cone, npc.Position, npc.Rotation, reach + body, degrees * MathF.PI / 360f, name));
                    break;
                case 10:
                    // Donut: the hole comes from the floor marker, scaled if the attack is a different size from the marker.
                    var (_, markerOuter, markerInner) = Omen(action);
                    if(markerOuter <= 0) break; // no marker to read the hole from: leave it alone rather than guess
                    zones.Add(new Zone(Shape.Donut, npc.Position, 0, reach, markerInner * reach / markerOuter, name));
                    break;
                case 4 or 12: zones.Add(new Zone(Shape.Rect, npc.Position, npc.Rotation, reach + body, MathF.Max(action.XAxisModifier, 2f) / 2f, name)); break;
                case 8:
                    var d = at - npc.Position;
                    zones.Add(new Zone(Shape.Rect, npc.Position, MathF.Atan2(d.X, d.Z), d.Length() + 2f, MathF.Max(action.XAxisModifier, 2f) / 2f, name));
                    break;
            }
        }
    }
}

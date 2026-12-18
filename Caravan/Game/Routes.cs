using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;

namespace Caravan.Game;

/// <summary>
/// How to walk from one zone to another, from the game's own map data: every map has link markers (the arrows
/// that lead to the neighbouring map), which say where the exits are and where they go.
/// </summary>
public static class Routes
{
    public readonly record struct Exit(uint To, float X, float Z);

    private static Dictionary<uint, List<Exit>>? exits;

    private static Dictionary<uint, List<Exit>> Exits()
    {
        if(exits != null) return exits;
        exits = new Dictionary<uint, List<Exit>>();
        var maps = Svc.Data.GetExcelSheet<Map>();
        var markers = Svc.Data.GetSubrowExcelSheet<MapMarker>();
        foreach(var map in maps)
        {
            var zone = map.TerritoryType.RowId;
            if(zone == 0 || map.MapMarkerRange == 0 || map.SizeFactor == 0 || !markers.TryGetRow(map.MapMarkerRange, out var rows)) continue;
            var scale = map.SizeFactor / 100f;
            foreach(var m in rows)
            {
                if(m.DataType != 1 || !maps.TryGetRow(m.DataKey.RowId, out var target)) continue;
                var to = target.TerritoryType.RowId;
                if(to == 0 || to == zone) continue;
                if(!exits.TryGetValue(zone, out var list)) exits[zone] = list = new List<Exit>();
                // Map pixels (0..2048) to world coordinates.
                list.Add(new Exit(to, (m.X - 1024f) / scale - map.OffsetX, (m.Y - 1024f) / scale - map.OffsetY));
            }
        }
        return exits;
    }

    /// <summary>The exit of <paramref name="from"/> to walk to on the way to <paramref name="to"/>: the closest one that starts a shortest route. Null if there is no walking route.</summary>
    public static Exit? NextExit(uint from, uint to, Vector3 me)
    {
        var all = Exits();
        if(from == to || !all.ContainsKey(from)) return null;
        // Breadth-first search backwards from the destination, so we know how far every zone is from it.
        var distance = new Dictionary<uint, int> { [to] = 0 };
        var queue = new Queue<uint>();
        queue.Enqueue(to);
        while(queue.Count > 0)
        {
            var zone = queue.Dequeue();
            foreach(var (other, list) in all)
                if(!distance.ContainsKey(other) && list.Any(e => e.To == zone)) { distance[other] = distance[zone] + 1; queue.Enqueue(other); }
        }
        if(!distance.TryGetValue(from, out var mine)) return null;
        Exit? best = null;
        foreach(var e in all[from])
        {
            if(!distance.TryGetValue(e.To, out var d) || d != mine - 1) continue;
            if(best == null || Vector2.Distance(new(e.X, e.Z), new(me.X, me.Z)) < Vector2.Distance(new(best.Value.X, best.Value.Z), new(me.X, me.Z))) best = e;
        }
        return best;
    }

    /// <summary>Where this zone's aetheryte stands, from the game's data, for when it is too far away to be seen.</summary>
    public static Vector3? AetherytePosition(uint zone)
    {
        foreach(var a in Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>())
        {
            if(!a.IsAetheryte || a.Territory.RowId != zone) continue;
            foreach(var l in a.Level)
                if(l.ValueNullable is { } level && level.Territory.RowId == zone) return new Vector3(level.X, level.Y, level.Z);
        }
        return null;
    }
}

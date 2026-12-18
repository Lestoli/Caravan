using System;
using System.Numerics;
using Caravan.Net;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using GameMap = FFXIVClientStructs.FFXIV.Client.Game.UI.Map;

namespace Caravan.Game;

/// <summary>
/// Works out where this character has to go next for the main story, using only what the game itself
/// knows: the Main Scenario guide, the quest log, and the markers the game puts on the map.
/// </summary>
public static unsafe class QuestInfo
{
    /// <summary>Why <see cref="Read"/> returned nothing, in plain words.</summary>
    public static string Problem = "";

    private static long rankTick;
    private static int completedCount;

    public static Objective? Read(Configuration config)
    {
        Problem = "";
        var qm = QuestManager.Instance();
        if(qm == null) return null;

        // The current class quest, if there is one to take or carry on with.
        Objective? classQuest = null;
        var tree = AgentScenarioTree.Instance();
        if(config.DoClassQuests && tree != null && tree->Data != null)
        {
            foreach(var id in tree->Data->JobQuestIds)
            {
                if(id == 0 || QuestManager.IsQuestComplete(id)) continue;
                if(qm->IsQuestAccepted(id)) classQuest = Step(id);
                else if(Svc.Data.GetExcelSheet<Quest>().TryGetRow(id | 0x10000u, out var jq) && jq.ClassJobLevel[0] <= Player.Level) classQuest = Accept(id);
                if(classQuest != null) break;
            }
        }

        // The main story.
        ushort accepted = 0, next = 0;
        if(tree != null && tree->Data != null)
        {
            var ids = tree->Data->MainScenarioQuestIds;
            for(var i = 0; i < 3; i++)
            {
                var id = ids[i];
                if(id == 0) continue;
                if(qm->IsQuestAccepted(id)) { accepted = id; break; }
                if(next == 0 && !QuestManager.IsQuestComplete(id)) next = id;
            }
        }
        if(accepted == 0)
        {
            // Guide not available: look through the quest log for a main story quest.
            foreach(ref var q in qm->NormalQuests)
            {
                if(q.QuestId == 0) continue;
                if(IsMainStory(q.QuestId)) { accepted = q.QuestId; break; }
            }
        }
        var story = accepted != 0 ? (config.DoDuties ? Duty(accepted) : null) ?? Step(accepted) : next != 0 ? Accept(next) : null;

        // Do whatever is in the zone we are standing in first (class quest before story), so the group does not
        // cross the map for one and back for the other. With nothing here: finish a class quest already started,
        // otherwise carry on with the story.
        if(classQuest != null && story != null)
        {
            Problem = "";
            var zone = Svc.ClientState.TerritoryType;
            if(classQuest.Zone == zone) return classQuest;
            if(story.Kind != 2 && story.Zone == zone) return story;
            return classQuest.Kind == 1 ? classQuest : story;
        }
        if(classQuest == null && story == null && Problem.Length == 0) Problem = "No main story quest found (is the Main Scenario guide shown on the HUD?)";
        return classQuest ?? story;
    }

    public static string QuestName(uint id)
    {
        return Svc.Data.GetExcelSheet<Quest>().TryGetRow((id & 0xFFFF) | 0x10000u, out var row) ? row.Name.ExtractText() : $"#{id}";
    }

    private static bool IsMainStory(ushort id)
    {
        return Svc.Data.GetExcelSheet<Quest>().TryGetRow(id | 0x10000u, out var row) && row.EventIconType.RowId == 3;
    }

    private static Objective? Accept(ushort id)
    {
        if(!Svc.Data.GetExcelSheet<Quest>().TryGetRow(id | 0x10000u, out var row) || row.IssuerLocation.ValueNullable is not { } lvl)
        {
            Problem = $"Don't know where quest {id} starts";
            return null;
        }
        return new Objective
        {
            Quest = id, Seq = 0, Kind = 0, Zone = lvl.Territory.RowId, X = lvl.X, Y = lvl.Y, Z = lvl.Z, Radius = 1f,
            DataId = row.IssuerStart.RowId, Name = row.Name.ExtractText(),
        };
    }

    private static Objective? Step(ushort id)
    {
        var map = GameMap.Instance();
        var qm = QuestManager.Instance();
        if(map == null) return null;

        // Find this quest's markers by id; failing that, the marker slot lines up with the quest's slot in the quest log.
        var slot = -1;
        var markers = map->QuestMarkers;
        for(var i = 0; i < markers.Length; i++) if((ushort)markers[i].ObjectiveId == id && markers[i].MarkerData.Count > 0) { slot = i; break; }
        var quests = qm->NormalQuests;
        for(var i = 0; i < quests.Length && slot < 0; i++) if(quests[i].QuestId == id) slot = i;
        if(slot < 0 || slot >= markers.Length) { Problem = $"Quest {id} is not in the quest log"; return null; }

        var zone = Svc.ClientState.TerritoryType;
        var me = Player.Position;
        MapMarkerData? best = null;
        var bestScore = float.MaxValue;
        foreach(ref var m in markers[slot].MarkerData.AsSpan())
        {
            // Prefer a marker in the zone we are in, then the closest one.
            var score = (m.TerritoryTypeId == zone ? 0f : 100000f) + Vector3.Distance(me, m.Position);
            if(score < bestScore) { bestScore = score; best = m; }
        }
        if(best is not { } b)
        {
            Problem = $"\"{QuestName(id)}\" has no map marker for this step (duty, cutscene or special step)";
            return null;
        }

        uint dataId = 0;
        if(b.LevelId != 0 && Svc.Data.GetExcelSheet<Level>().TryGetRow(b.LevelId, out var lvl)) dataId = lvl.Object.RowId;
        return new Objective
        {
            Quest = id, Seq = QuestManager.GetQuestSequence(id), Kind = 1, Zone = b.TerritoryTypeId,
            X = b.Position.X, Y = b.Position.Y, Z = b.Position.Z, Radius = float.IsFinite(b.Radius) ? Math.Clamp(b.Radius, 1f, 60f) : 1f, DataId = dataId, Name = QuestName(id),
        };
    }

    private static readonly System.Collections.Generic.Dictionary<ushort, uint[]> dutyCache = new();

    /// <summary>A dungeon or trial this quest has unlocked and that this character has not cleared yet.</summary>
    private static Objective? Duty(ushort quest)
    {
        if(!dutyCache.TryGetValue(quest, out var duties))
        {
            var list = new System.Collections.Generic.List<uint>();
            foreach(var c in Svc.Data.GetExcelSheet<ContentFinderCondition>())
                if(c.UnlockCriteria.RowId == (quest | 0x10000u) && c.ContentLinkType == 1 && c.Content.RowId != 0) list.Add(c.RowId);
            dutyCache[quest] = duties = list.ToArray();
        }
        foreach(var id in duties)
        {
            var c = Svc.Data.GetExcelSheet<ContentFinderCondition>().GetRow(id);
            if(!UIState.IsInstanceContentUnlocked(c.Content.RowId) || UIState.IsInstanceContentCompleted(c.Content.RowId)) continue;
            return new Objective { Quest = quest, Seq = QuestManager.GetQuestSequence(quest), Kind = 2, DataId = id, Name = c.Name.ExtractText() };
        }
        return null;
    }

    private static uint warpZone;
    private static readonly System.Collections.Generic.List<(uint DataId, Vector3 Pos, uint To)> warps = new();

    /// <summary>
    /// A ferry skipper, airship ticketer or similar in this zone who can take us to another zone, from the game's own data.
    /// </summary>
    public static (uint DataId, Vector3 Pos)? WarpNpc(uint fromZone, uint toZone)
    {
        if(warpZone != fromZone)
        {
            warpZone = fromZone;
            warps.Clear();
            var npcs = Svc.Data.GetExcelSheet<ENpcBase>();
            var warpSheet = Svc.Data.GetExcelSheet<Warp>();
            foreach(var lvl in Svc.Data.GetExcelSheet<Level>())
            {
                if(lvl.Territory.RowId != fromZone || lvl.Object.RowId is < 1000000 or > 1099999 || !npcs.TryGetRow(lvl.Object.RowId, out var npc)) continue;
                foreach(var d in npc.ENpcData)
                    if(d.RowId != 0 && warpSheet.TryGetRow(d.RowId, out var w) && w.TerritoryType.RowId != 0 && w.TerritoryType.RowId != fromZone)
                        warps.Add((npc.RowId, new Vector3(lvl.X, lvl.Y, lvl.Z), w.TerritoryType.RowId));
            }
        }
        var me = Player.Position;
        (uint, Vector3)? best = null;
        // Also anyone standing nearby right now (not every NPC is in the location data).
        foreach(var o in Svc.Objects)
        {
            if(o.ObjectKind != Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventNpc || !o.IsTargetable) continue;
            if(!Svc.Data.GetExcelSheet<ENpcBase>().TryGetRow(o.BaseId, out var near)) continue;
            foreach(var d in near.ENpcData)
                if(d.RowId != 0 && Svc.Data.GetExcelSheet<Warp>().TryGetRow(d.RowId, out var w) && w.TerritoryType.RowId == toZone
                    && (best == null || Vector3.Distance(me, o.Position) < Vector3.Distance(me, best.Value.Item2))) best = (o.BaseId, o.Position);
        }
        if(best != null) return best;
        foreach(var w in warps)
            if(w.To == toZone && (best == null || Vector3.Distance(me, w.Pos) < Vector3.Distance(me, best.Value.Item2))) best = (w.DataId, w.Pos);
        return best;
    }

    /// <summary>Everything the game currently says about this character's quests, for a problem report.</summary>
    public static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        var qm = QuestManager.Instance();
        var tree = AgentScenarioTree.Instance();
        if(tree != null && tree->Data != null)
        {
            sb.Append("Story guide quests:");
            foreach(var id in tree->Data->MainScenarioQuestIds) sb.Append($" {id}{(id != 0 && qm->IsQuestAccepted(id) ? "(accepted)" : id != 0 && QuestManager.IsQuestComplete(id) ? "(done)" : "")}");
            sb.Append("  class quests:");
            foreach(var id in tree->Data->JobQuestIds) sb.Append($" {id}{(id != 0 && qm->IsQuestAccepted(id) ? "(accepted)" : "")}");
            sb.AppendLine();
        }
        else sb.AppendLine("Story guide: not available");

        sb.AppendLine("Quest log:");
        var quests = qm->NormalQuests;
        for(var i = 0; i < quests.Length; i++)
            if(quests[i].QuestId != 0) sb.AppendLine($"  slot {i}: #{quests[i].QuestId} \"{QuestName(quests[i].QuestId)}\" seq {quests[i].Sequence}");

        sb.AppendLine("Quest markers:");
        var map = GameMap.Instance();
        var markers = map->QuestMarkers;
        for(var i = 0; i < markers.Length; i++)
            foreach(ref var m in markers[i].MarkerData.AsSpan())
                sb.AppendLine($"  slot {i} objective {markers[i].ObjectiveId}: level {m.LevelId} icon {m.IconId} zone {m.TerritoryTypeId} at {m.Position.X:F1},{m.Position.Y:F1},{m.Position.Z:F1} radius {m.Radius:F1} data {m.DataId} type {m.MarkerType} target {(m.LevelId != 0 && Svc.Data.GetExcelSheet<Level>().TryGetRow(m.LevelId, out var l) ? l.Object.RowId : 0)}");

        sb.AppendLine("Minimap markers:");
        var hud = AgentHUD.Instance();
        if(hud != null)
            foreach(ref var m in hud->MapMarkers.AsSpan())
                sb.AppendLine($"  objective {m.ObjectiveId} icon {m.IconId} zone {m.TerritoryTypeId} at {m.Position.X:F1},{m.Position.Y:F1},{m.Position.Z:F1} radius {m.Radius:F1} level {m.LevelId}");
        return sb.ToString();
    }

    public static string ZoneName(uint zone) =>
        Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(zone, out var row) ? row.PlaceName.ValueNullable?.Name.ExtractText() ?? "" : "";

    /// <summary>
    /// When the objective is in another zone the game shows a marker at the exit to take. Returns its position.
    /// </summary>
    public static Vector3? ZoneExitMarker(uint quest)
    {
        var hud = AgentHUD.Instance();
        if(hud == null) return null;
        var me = Player.Position;
        Vector3? exact = null, any = null;
        foreach(ref var m in hud->MapMarkers.AsSpan())
        {
            if((ushort)m.ObjectiveId != (ushort)quest) continue;
            if(m.IconId is >= 60490 and <= 60499) { if(exact == null || Vector3.Distance(me, m.Position) < Vector3.Distance(me, exact.Value)) exact = m.Position; }
            else any ??= m.Position;
        }
        return exact ?? any;
    }

    /// <summary>How far along this character is: number of finished quests, then the step of the current one.</summary>
    public static long Rank(Objective? current)
    {
        var now = Environment.TickCount64;
        if(now - rankTick > 15000 || rankTick == 0)
        {
            rankTick = now;
            var n = 0;
            foreach(var row in Svc.Data.GetExcelSheet<Quest>())
            {
                if(row.RowId < 0x10000 || row.Name.IsEmpty) continue;
                if(QuestManager.IsQuestComplete((ushort)(row.RowId & 0xFFFF))) n++;
            }
            completedCount = n;
        }
        return completedCount * 256L + (current?.Kind >= 1 ? current.Seq : 0);
    }
}

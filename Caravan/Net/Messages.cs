using System.Collections.Generic;
using System.Numerics;

namespace Caravan.Net;

/// <summary>Where a character has to go next for its own quest, read from the game's own quest markers.</summary>
public sealed class Objective
{
    public uint Quest;      // quest row id (low 16 bits)
    public byte Seq;        // quest sequence at the time this was read
    public byte Kind;       // 0 = go accept the quest, 1 = quest step, 2 = clear a duty (DataId = duty finder id)
    public uint Zone;       // territory id
    public float X, Y, Z;
    public float Radius;
    public uint DataId;     // npc / object to use there, 0 if unknown
    public string Name = "";

    public Vector3 Pos => new(X, Y, Z);
    public bool Same(Objective? o) => o != null && o.Quest == Quest && o.Seq == Seq && o.Kind == Kind && o.Zone == Zone
        && Vector3.DistanceSquared(o.Pos, Pos) < 4f;
    public override string ToString() => Kind == 2 ? $"Clear duty \"{Name}\" (#{DataId})"
        : $"{(Kind == 0 ? "Accept" : "Step")} \"{Name}\" #{Quest} seq {Seq} in zone {Zone} at {X:F0},{Y:F0},{Z:F0}";
}

/// <summary>What every client tells the others about itself, several times a second.</summary>
public sealed class MemberState
{
    public ulong Cid;
    public uint EntityId;
    public string Name = "";
    public ushort World;
    public uint Job;
    public byte Role;       // 0 tank, 1 healer, 2 dps
    public int Level;
    public uint Hp, MaxHp;
    public uint Zone;
    public byte Inst;       // which copy of the zone, when a crowded zone is split into instances (0 = not split)
    public bool InstStuck;  // tried to change instance several times and could not; the group stops waiting for it
    public float X, Y, Z;
    public bool Combat, Busy, Dead;
    public int Pid;         // process id, so another client can let this one take focus
    public string Ver = ""; // Caravan version on that client; one that is behind ignores options it does not know
    public long Rank;       // how far along the story this character is; lowest goes first
    public Objective? Obj;
    public string Status = "";

    [System.Text.Json.Serialization.JsonIgnore] public long SeenTick;
    [System.Text.Json.Serialization.JsonIgnore] public Vector3 Pos => new(X, Y, Z);
    [System.Text.Json.Serialization.JsonIgnore] public float HpPct => MaxHp == 0 ? 100f : Hp * 100f / MaxHp;
}

/// <summary>What the leader tells everyone to do.</summary>
public sealed class Order
{
    public ulong Leader;
    public bool Hold;           // leader is waiting for the group; nobody starts anything new
    public Objective? Rally;    // where the whole group is going
    public string Note = "";
}

/// <summary>One line on the wire.</summary>
public sealed class Packet
{
    public string T = "";       // "s" state, "o" order, "c" command
    public MemberState? S;
    public Order? O;
    public string? Cmd;         // "run", "stop", "leader", "full+", "full-", "arrange", "order", "main", "focus", "perf", "min", "ui"
    public ulong Arg;
    public List<ulong>? List;   // "arrange" and "order": who has which window slot, main window first
}

using System;
using System.Numerics;
using Dalamud.Plugin.Ipc;
using ECommons.DalamudServices;
using ECommons.GameHelpers;

namespace Caravan.Game;

/// <summary>Walking. All pathfinding is done by the vnavmesh plugin; this only asks it for routes.</summary>
public sealed class Nav
{
    private readonly ICallGateSubscriber<bool> isReady = Svc.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
    private readonly ICallGateSubscriber<Vector3, bool, float, bool> moveCloseTo = Svc.PluginInterface.GetIpcSubscriber<Vector3, bool, float, bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo");
    private readonly ICallGateSubscriber<bool> pathfinding = Svc.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
    private readonly ICallGateSubscriber<bool> running = Svc.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
    private readonly ICallGateSubscriber<Vector3, bool, float, Vector3?> floor = Svc.PluginInterface.GetIpcSubscriber<Vector3, bool, float, Vector3?>("vnavmesh.Query.Mesh.PointOnFloor");
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> nearest = Svc.PluginInterface.GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint");
    private readonly ICallGateSubscriber<System.Collections.Generic.List<Vector3>, bool, object> walkTo = Svc.PluginInterface.GetIpcSubscriber<System.Collections.Generic.List<Vector3>, bool, object>("vnavmesh.Path.MoveTo");
    private readonly ICallGateSubscriber<object> stop = Svc.PluginInterface.GetIpcSubscriber<object>("vnavmesh.Path.Stop");

    private Vector3 lastDest;
    private float lastRange;
    private long lastRequest;
    private Vector3 progressPos;
    private long progressTick;
    private bool active;

    /// <summary>vnavmesh is installed and has finished building the current zone.</summary>
    public bool Ready
    {
        get { try { return isReady.InvokeFunc(); } catch { return false; } }
    }
    public bool Installed
    {
        get { try { isReady.InvokeFunc(); return true; } catch { return false; } }
    }
    public bool Busy
    {
        get { try { return running.InvokeFunc() || pathfinding.InvokeFunc(); } catch { return false; } }
    }
    /// <summary>We asked to move but the character has not gone anywhere for a few seconds.</summary>
    public bool Stuck => active && Environment.TickCount64 - progressTick > 6000;

    /// <summary>Walk to within <paramref name="range"/> of a point. Safe to call every tick.</summary>
    public void MoveTo(Vector3 dest, float range)
    {
        var now = Environment.TickCount64;
        var me = Player.Position;
        if(!active || Vector3.Distance(me, progressPos) > 1f) { progressPos = me; progressTick = now; }
        active = true;

        var destMoved = Vector3.Distance(dest, lastDest) > 2f || MathF.Abs(range - lastRange) > 0.5f;
        var since = now - lastRequest;
        var busy = Busy;
        // Ask again when the goal moved, when vnavmesh went idle before we got there, or when stuck.
        if((destMoved && since > 700) || (!busy && since > 1200) || (now - progressTick > 3000 && since > 3000))
        {
            if(!Ready) return;
            try { moveCloseTo.InvokeFunc(dest, false, MathF.Max(range, 0.3f)); } catch { }
            lastDest = dest;
            lastRange = range;
            lastRequest = now;
        }
    }

    /// <summary>The walkable spot at a map position whose height we do not know. Null if there is none.</summary>
    public Vector3? OnFloor(float x, float z)
    {
        try
        {
            return floor.InvokeFunc(new Vector3(x, 1024f, z), false, 5f) ?? nearest.InvokeFunc(new Vector3(x, Player.Position.Y, z), 10f, 200f);
        }
        catch { return null; }
    }

    /// <summary>Walk in a straight line to a point, without pathfinding (for stepping through a zone exit).</summary>
    public void WalkStraight(Vector3 dest)
    {
        active = true;
        lastRequest = Environment.TickCount64;
        lastDest = dest;
        try { walkTo.InvokeAction(new System.Collections.Generic.List<Vector3> { dest }, false); } catch { }
    }

    public void Stop()
    {
        if(!active) return;
        active = false;
        try { stop.InvokeAction(); } catch { }
    }
}

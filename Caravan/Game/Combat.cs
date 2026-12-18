using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Caravan.Game;

/// <summary>
/// Group fighting: everyone attacks the same enemy, and each character plays its job from the rotation engine.
/// </summary>
public sealed unsafe class Combat
{
    private readonly Nav nav;
    private readonly Rotation.Engine engine;

    public Combat(Nav nav, Rotation.Engine engine) { this.nav = nav; this.engine = engine; }

    public bool HasRotation => engine.Has(Player.ClassJob.RowId);

    /// <summary>The enemy the whole group should be hitting: something that is attacking one of us.</summary>
    public static IBattleNpc? FindEnemy(HashSet<uint> groupEntityIds)
    {
        IBattleNpc? best = null;
        var me = Player.Position;
        foreach(var o in Svc.Objects)
        {
            if(o is not IBattleNpc npc || npc.IsDead || !npc.IsTargetable || npc.CurrentHp == 0) continue;
            if(npc.BattleNpcKind != BattleNpcSubKind.Combatant || !Hostile(npc)) continue;
            if(!groupEntityIds.Contains((uint)npc.TargetObjectId)) continue;
            if(Vector3.Distance(me, npc.Position) > 50f) continue;
            // Everyone sees the same ids, so everyone picks the same enemy.
            if(best == null || npc.EntityId < best.EntityId) best = npc;
        }
        return best;
    }

    /// <summary>Get in range of a target and play the rotation on it. <paramref name="move"/> false = something else is steering.</summary>
    public void Fight(IBattleChara enemy, bool builtIn, HashSet<uint> allies, bool move = true)
    {
        if(Svc.Targets.Target?.GameObjectId != enemy.GameObjectId) Svc.Targets.Target = enemy;
        var melee = Player.ClassJob.ValueNullable?.Role is 1 or 2;
        var wanted = (melee ? 2.5f : 18f) + enemy.HitboxRadius;
        var dist = Vector3.Distance(Player.Position, enemy.Position);
        if(move)
        {
            if(dist > wanted) nav.MoveTo(enemy.Position, wanted - 0.7f);
            else nav.Stop();
        }
        if(builtIn) engine.Tick(enemy, allies, Player.IsMoving);
    }

    /// <summary>Out of combat: heals, raises and upkeep from the rotation. True if something was used.</summary>
    public bool Upkeep(HashSet<uint> allies) => engine.Tick(null, allies, Player.IsMoving);

    /// <summary>True if the game would let us attack this (rules out guards and other friendly fighters).</summary>
    public static bool Hostile(IGameObject o) =>
        ActionManager.CanUseActionOnTarget(7, (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)o.Address);
}

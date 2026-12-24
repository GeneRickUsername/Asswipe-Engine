using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The riposte throw. A parry (ParrySystem, window opened by RiposteSystem) knocks the attacker's weapon off its line and the weapon's second-order
/// spring (WeaponDynamicsSystem) brings it home; until it is back the attacker can't start another blow, so the opening is as
/// long as the weapon takes, not a timer. The defender's riposte window is that recovery time plus the grace in RiposteConfig.
///
/// <para><b>Riposte.</b> Within the window a press throws a strike from the pose graph with the hand that parried (a weapon
/// is its own riposte) or, unarmed, with the hand that did not. Attack (light) goes for the attacker's limb that threw the
/// blow (the forearm of a parried punch, the shin of a checked kick); heavy goes for the vitals (the strike's own aim: the
/// jaw for a jab, the temple for a hook).</para>
/// </summary>
public sealed class CounterSystem : EntitySystem
{
    [Dependency] private PoseGraphSystem _graphs = default!;
    [Dependency] private VitalPointSystem _vitals = default!;

    /// <summary>Last riposte thrown (tests, debug): who, at whom, the hand, the move and what it aimed at.</summary>
    public (Entity From, Entity At, AttackLimb Hand, string Move, string Spot) LastCounter { get; private set; }
    public int CounterCount { get; private set; }

    /// <summary>A press while the counter window is open: throws the counter. False when there is none to throw.</summary>
    public bool TryCounter(Entity e, ref CombatActionComponent a, CombatWeaponPrototype? w, in CombatActionIntent intent)
    {
        if (w == null || w.IsRanged || !w.IsPoseGraph || a.CounterWindow <= 0f) return false;
        Entity from = a.CounterFrom;
        if (from == Entity.Null || !SkeletonHierarchy.IsAlive(from)) return false;
        bool open = a.State is CombatActionState.Idle or CombatActionState.Recovery;
        if (!open) return false;
        w.ResolveGraph();
        int guard = _graphs.GuardOf(e, ref a, w);
        int pick = CounterMove(e, w, guard, CombatRules.PhysicalLimb(e, a.CounterHand));
        if (pick < 0) return false;

        // Throw from the guard.
        a.State = CombatActionState.Idle;
        a.PoseFrom = a.PoseTo = guard;
        a.Blocking = false;
        a.Defense = AutoDefense.None;
        bool atLimb = !intent.Heavy;
        string? limb = a.CounterLimbBone;
        _graphs.GoTo(e, ref a, w, pick, chained: false);
        a.StrikeTarget = from;
        CombatRules.SquareUp(e, from);
        a.Countering = true;
        a.AimOverride = atLimb ? limb : null;
        a.CounterWindow = 0f;
        var node = w.PoseGraph[pick];
        LastCounter = (e, from, CombatRules.PhysicalLimb(e, node.Limb), node.Name, a.AimOverride ?? _vitals.AimSpot(node));
        CounterCount++;
        return true;
    }

    /// <summary>The strike a counter throws with <paramref name="hand"/>: one of the guard's straight strikes with that hand
    /// first, then any strike with it, then any strike in the guard's pool.</summary>
    private static int CounterMove(Entity e, CombatWeaponPrototype w, int guard, AttackLimb hand)
    {
        var pool = CombatRules.PressPool(w, guard).ToList();
        bool IsStrike(int i) => w.PoseGraph[i] is { Stage: PoseStage.Strike, Kind: MoveKind.Strike, Clinch: false }
            && FreeLimbStrikeSystem.CanUse(e, w, w.PoseGraph[i]);
        foreach (int i in pool) if (IsStrike(i) && w.PoseGraph[i].Limb == hand) return i;
        for (int i = 0; i < w.PoseGraph.Count; i++) if (IsStrike(i) && w.PoseGraph[i].Limb == hand) return i;
        foreach (int i in pool) if (IsStrike(i)) return i;
        return -1;
    }
}

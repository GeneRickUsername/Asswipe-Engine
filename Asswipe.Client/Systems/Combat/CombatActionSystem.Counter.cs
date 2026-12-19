using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The riposte. A parry (CombatActionSystem.Parry) knocks the attacker's weapon off its line and the weapon's second-order
/// spring (WeaponDynamicsSystem) brings it home; until it is back the attacker can't start another blow, so the opening is as
/// long as the weapon takes, not a timer. The defender's riposte window is that recovery time plus <see cref="CounterGrace"/>.
///
/// <para><b>Riposte.</b> Within the window a press throws a strike from the pose graph with the hand that parried (a weapon
/// is its own riposte) or, unarmed, with the hand that did not. Attack (light) goes for the attacker's limb that threw the
/// blow (the forearm of a parried punch, the shin of a checked kick); heavy goes for the vitals (the strike's own aim: the
/// jaw for a jab, the temple for a hook).</para>
/// </summary>
public sealed partial class CombatActionSystem
{
    /// <summary>Seconds after the parry's recovery in which the defender can still answer.</summary>
    public float CounterGrace = 0.4f;

    /// <summary>Last riposte thrown (tests, debug): who, at whom, the hand, the move and what it aimed at.</summary>
    public (Entity From, Entity At, AttackLimb Hand, string Move, string Spot) LastCounter { get; private set; }
    public int CounterCount { get; private set; }

    /// <summary>
    /// <paramref name="attacker"/>'s blow was stopped on <paramref name="defender"/>'s guard (on <paramref name="guardBone"/>):
    /// opens the defender's riposte for <paramref name="recovery"/> (how long the attacker's weapon takes to come back) plus
    /// <see cref="CounterGrace"/>, with the hand that parried (armed) or the free hand (unarmed).
    /// </summary>
    private void BlockedBy(Entity attacker, Entity defender, string guardBone, float recovery)
    {
        if (!SkeletonHierarchy.IsAlive(attacker) || !attacker.Has<CombatActionComponent>()) return;
        var weapon = CurrentWeapon(attacker);
        ref var a = ref attacker.Get<CombatActionComponent>();
        var atk = CurrentAttack(weapon, a);
        if (!SkeletonHierarchy.IsAlive(defender) || !defender.Has<CombatActionComponent>()) return;
        ref var d = ref defender.Get<CombatActionComponent>();
        d.CounterFrom = attacker;
        d.CounterWindow = MathF.Max(0f, recovery) + CounterGrace;
        bool guardLeft = guardBone.EndsWith(".L", StringComparison.Ordinal);
        bool guardRight = guardBone.EndsWith(".R", StringComparison.Ordinal);
        var dw = CurrentWeapon(defender);
        bool armed = dw != null && dw.Kind != WeaponKind.Unarmed && dw.Kind != WeaponKind.Shield;
        d.CounterHand = RiposteHand(guardLeft, guardRight, armed);
        d.CounterLimbBone = atk != null ? ThrowingBone(atk.Limb) : "forearm.R";
    }

    /// <summary>The hand a riposte is thrown with: the hand that parried when it holds a weapon (it is the weapon's own
    /// riposte), else the other one (the parrying forearm stays up).</summary>
    public static AttackLimb RiposteHand(bool guardLeft, bool guardRight, bool armed)
    {
        if (armed) return guardLeft ? AttackLimb.HandL : AttackLimb.HandR;
        return guardLeft ? AttackLimb.HandR : guardRight ? AttackLimb.HandL : AttackLimb.HandL;
    }

    /// <summary>The bone of the attacker's limb a counter at that limb goes for.</summary>
    private static string ThrowingBone(AttackLimb limb) => limb switch
    {
        AttackLimb.HandL => "forearm.L",
        AttackLimb.HandR => "forearm.R",
        AttackLimb.ElbowL => "upper_arm.L",
        AttackLimb.ElbowR => "upper_arm.R",
        AttackLimb.FootL => "shin.L",
        AttackLimb.FootR => "shin.R",
        AttackLimb.KneeL => "thigh.L",
        AttackLimb.KneeR => "thigh.R",
        _ => "forearm.R",
    };

    /// <summary>A press while the counter window is open: throws the counter. False when there is none to throw.</summary>
    private bool TryCounter(Entity e, ref CombatActionComponent a, CombatWeaponPrototype? w, in CombatActionIntent intent)
    {
        if (w == null || w.IsRanged || !w.IsPoseGraph || a.CounterWindow <= 0f) return false;
        Entity from = a.CounterFrom;
        if (from == Entity.Null || !SkeletonHierarchy.IsAlive(from)) return false;
        bool open = a.State is CombatActionState.Idle or CombatActionState.Recovery;
        if (!open) return false;
        w.ResolveGraph();
        int guard = GuardOf(e, ref a, w);
        int pick = CounterMove(w, guard, a.CounterHand);
        if (pick < 0) return false;

        // Throw from the guard.
        a.State = CombatActionState.Idle;
        a.PoseFrom = a.PoseTo = guard;
        a.Blocking = false;
        a.Defense = AutoDefense.None;
        bool atLimb = !intent.Heavy;
        string? limb = a.CounterLimbBone;
        GoTo(e, ref a, w, pick, chained: false);
        a.StrikeTarget = from;
        SquareUp(e, from);
        a.Countering = true;
        a.AimOverride = atLimb ? limb : null;
        a.CounterWindow = 0f;
        var node = w.PoseGraph[pick];
        LastCounter = (e, from, node.Limb, node.Name, a.AimOverride ?? _vitals.AimSpot(node));
        CounterCount++;
        return true;
    }

    /// <summary>The strike a counter throws with <paramref name="hand"/>: one of the guard's straight strikes with that hand
    /// first, then any strike with it, then any strike in the guard's pool.</summary>
    private static int CounterMove(CombatWeaponPrototype w, int guard, AttackLimb hand)
    {
        var pool = PressPool(w, guard).ToList();
        bool IsStrike(int i) => w.PoseGraph[i] is { Stage: PoseStage.Strike, Kind: MoveKind.Strike, Clinch: false };
        foreach (int i in pool) if (IsStrike(i) && w.PoseGraph[i].Limb == hand) return i;
        for (int i = 0; i < w.PoseGraph.Count; i++) if (IsStrike(i) && w.PoseGraph[i].Limb == hand) return i;
        foreach (int i in pool) if (IsStrike(i)) return i;
        return -1;
    }
}

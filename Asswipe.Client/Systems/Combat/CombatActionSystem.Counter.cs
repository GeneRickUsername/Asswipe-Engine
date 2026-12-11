using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Block lockout and counters.
///
/// <para><b>Lockout.</b> A blow that is blocked (bound on the guard, knocked back off it, or stopped by a weapon or shield)
/// costs the attacker its next one: for the bind and then <see cref="BlockLockout"/> seconds it can't start a blow, and
/// what it had queued is dropped, so it can't cancel the defender's block with another strike.</para>
///
/// <para><b>Counter.</b> The defender gets the opening: during the bind, or within <see cref="CounterGrace"/> seconds of a
/// block, a press throws a strike from the pose graph with the hand that is not holding the guard. Attack (light) goes for
/// the attacker's limb that threw the blow (the forearm held on the guard, the shin of a checked kick); heavy goes for the
/// vitals (the strike's own aim: the jaw for a jab, the temple for a hook).</para>
/// </summary>
public sealed partial class CombatActionSystem
{
    /// <summary>Seconds after the bind (or the block) in which a blocked attacker can't throw again.</summary>
    public float BlockLockout = 0.45f;
    /// <summary>Seconds after the bind (or the block) in which the defender can still counter.</summary>
    public float CounterGrace = 0.4f;

    /// <summary>Last block lockout (tests, debug): the attacker and its seconds of lockout.</summary>
    public (Entity Attacker, float Seconds) LastLockout { get; private set; }
    /// <summary>Last counter (tests, debug): who, at whom, the hand, the move and what it aimed at.</summary>
    public (Entity From, Entity At, AttackLimb Hand, string Move, string Spot) LastCounter { get; private set; }
    public int CounterCount { get; private set; }

    /// <summary>
    /// <paramref name="attacker"/>'s blow was stopped on <paramref name="defender"/>'s guard (on <paramref name="guardBone"/>),
    /// held there for <paramref name="hold"/> seconds: locks the attacker out and opens the defender's counter.
    /// </summary>
    private void BlockedBy(Entity attacker, Entity defender, string guardBone, float hold)
    {
        if (!SkeletonHierarchy.IsAlive(attacker) || !attacker.Has<CombatActionComponent>()) return;
        var weapon = CurrentWeapon(attacker);
        ref var a = ref attacker.Get<CombatActionComponent>();
        var atk = CurrentAttack(weapon, a);
        float lockout = MathF.Max(0f, hold) + BlockLockout;
        a.BlockedLockout = MathF.Max(a.BlockedLockout, lockout);
        a.ChainQueued = a.QueuedStart = false;
        LastLockout = (attacker, lockout);

        if (!SkeletonHierarchy.IsAlive(defender) || !defender.Has<CombatActionComponent>()) return;
        ref var d = ref defender.Get<CombatActionComponent>();
        d.CounterFrom = attacker;
        d.CounterWindow = MathF.Max(0f, hold) + CounterGrace;
        // The hand that is free: the other side from the guarding limb (a weapon or shield guards on the right by default).
        bool guardLeft = guardBone.EndsWith(".L", StringComparison.Ordinal);
        bool guardRight = guardBone.EndsWith(".R", StringComparison.Ordinal);
        d.CounterHand = guardLeft ? AttackLimb.HandR : guardRight ? AttackLimb.HandL : AttackLimb.HandL;
        d.CounterLimbBone = atk != null ? ThrowingBone(atk.Limb) : "forearm.R";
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
        bool open = a.State == CombatActionState.Bound ? !a.BindAttacker : a.State is CombatActionState.Idle or CombatActionState.Recovery;
        if (!open) return false;
        w.ResolveGraph();
        int pick = CounterMove(w, a.CounterHand);
        if (pick < 0) return false;

        // Let go of the bind on this side (the attacker's limb stays held on the guard's rail until its own bind runs
        // out: that is the opening) and throw from the guard.
        if (a.State == CombatActionState.Bound) a.BindWith = Entity.Null;
        int guard = GuardIndex(w);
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
        LastCounter = (e, from, node.Limb, node.Name, a.AimOverride ?? AimSpot(node));
        CounterCount++;
        return true;
    }

    /// <summary>The strike a counter throws with <paramref name="hand"/>: one of the guard's straight strikes with that hand
    /// first, then any strike with it, then any strike in the guard's pool.</summary>
    private static int CounterMove(CombatWeaponPrototype w, AttackLimb hand)
    {
        int guard = GuardIndex(w);
        var pool = PressPool(w, guard).ToList();
        bool IsStrike(int i) => w.PoseGraph[i] is { Stage: PoseStage.Strike, Kind: MoveKind.Strike, Clinch: false };
        foreach (int i in pool) if (IsStrike(i) && w.PoseGraph[i].Limb == hand) return i;
        for (int i = 0; i < w.PoseGraph.Count; i++) if (IsStrike(i) && w.PoseGraph[i].Limb == hand) return i;
        foreach (int i in pool) if (IsStrike(i)) return i;
        return -1;
    }
}

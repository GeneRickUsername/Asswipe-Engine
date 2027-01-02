using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Opens the riposte. A parry (ParrySystem) knocks the attacker's weapon off its line and the weapon's
/// second-order spring (WeaponDynamicsSystem) brings it home; until it is back the attacker can't start another blow, so the
/// opening is as long as the weapon takes, not a timer. The defender's riposte window is that recovery time plus
/// <see cref="RiposteConfigComponent.CounterGrace"/>. Throwing the counter itself stays with CounterSystem.TryCounter,
/// which needs the pose graph.
/// </summary>
public sealed class RiposteSystem : EntitySystem
{
    [Dependency] private CombatWeaponrySystem _weaponry = default!;

    private static RiposteConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<RiposteConfigComponent>() ? e.Get<RiposteConfigComponent>() : new RiposteConfigComponent();

    /// <summary>
    /// <paramref name="attacker"/>'s blow was stopped on <paramref name="defender"/>'s guard (on <paramref name="guardBone"/>):
    /// opens the defender's riposte for <paramref name="recovery"/> (how long the attacker's weapon takes to come back) plus the
    /// grace, with the hand that parried (armed) or the free hand (unarmed).
    /// </summary>
    public void BlockedBy(Entity attacker, Entity defender, string guardBone, float recovery)
    {
        if (!SkeletonHierarchy.IsAlive(attacker) || !attacker.Has<CombatActionComponent>()) return;
        var weapon = _weaponry.CurrentWeapon(attacker);
        ref var a = ref attacker.Get<CombatActionComponent>();
        var atk = CombatRules.CurrentAttack(attacker, weapon, a);
        if (!SkeletonHierarchy.IsAlive(defender) || !defender.Has<CombatActionComponent>()) return;
        var cfg = Config(defender);
        ref var d = ref defender.Get<CombatActionComponent>();
        d.CounterFrom = attacker;
        d.CounterWindow = MathF.Max(0f, recovery) + cfg.CounterGrace;
        bool guardLeft = guardBone.EndsWith(".L", StringComparison.Ordinal);
        bool guardRight = guardBone.EndsWith(".R", StringComparison.Ordinal);
        var dw = _weaponry.CurrentWeapon(defender);
        bool armed = dw != null && dw.Kind != WeaponKind.Unarmed && dw.Kind != WeaponKind.Shield;
        d.CounterHand = RiposteHand(guardLeft, guardRight, armed);
        d.CounterLimbBone = atk != null ? ThrowingBone(cfg, CombatRules.PhysicalLimb(attacker, atk.Limb)) : cfg.FallbackBone;
    }

    /// <summary><paramref name="winner"/> got past <paramref name="loser"/>'s arm (a won bind): an opening of <paramref name="seconds"/>.</summary>
    public void Open(Entity winner, bool winnerLeft, bool armed, Entity loser, bool loserLeft, float seconds)
    {
        if (!winner.Has<CombatActionComponent>()) return;
        ref var a = ref winner.Get<CombatActionComponent>();
        a.CounterFrom = loser;
        a.CounterWindow = MathF.Max(a.CounterWindow, seconds);
        a.CounterHand = RiposteHand(winnerLeft, !winnerLeft, armed);
        a.CounterLimbBone = ThrowingBone(Config(winner), loserLeft ? AttackLimb.HandL : AttackLimb.HandR);
    }

    /// <summary>The hand a riposte is thrown with: the hand that parried when it holds a weapon (it is the weapon's own
    /// riposte), else the other one (the parrying forearm stays up).</summary>
    public static AttackLimb RiposteHand(bool guardLeft, bool guardRight, bool armed)
    {
        if (armed) return guardLeft ? AttackLimb.HandL : AttackLimb.HandR;
        return guardLeft ? AttackLimb.HandR : guardRight ? AttackLimb.HandL : AttackLimb.HandL;
    }

    /// <summary>The bone of the attacker's limb a counter at that limb goes for.</summary>
    private static string ThrowingBone(in RiposteConfigComponent cfg, AttackLimb limb)
    {
        foreach (var lb in cfg.LimbBones) if (lb.Limb == limb) return lb.Bone;
        return cfg.FallbackBone;
    }
}

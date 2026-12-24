using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Sweeps actual weapon geometry and exposes impact recoil for blades and limbs.
/// </summary>
public sealed class BladeContactSystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private BladeGeometrySystem _blades = default!;
    [Dependency] private BlockSystem _blocks = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private WeaponReachSystem _reach = default!;
    [Dependency] private WeaponDynamicsSystem _dynamics = default!;

    /// <summary>The weapon's spring profile for this fighter's arm.</summary>
    public WeaponSpringProfile SpringOf(Entity e, CombatWeaponPrototype w, AttackLimb limb) =>
        WeaponSpringProfile.Of(w, LimbConditionComponent.StrengthOf(e, CombatRules.LimbOf(limb)) * MathF.Sqrt(AttributesComponent.StrengthOf(e)));

    /// <summary>How far the weapon (or fist) a fighter strikes with on <paramref name="limb"/>'s side is off its pose (world, m).</summary>
    public Vector3 WeaponOffsetOf(Entity e, AttackLimb limb) => _dynamics.OffsetOf(e, CombatRules.LeftLimb(limb));

    /// <summary>The weapon on <paramref name="e"/>'s <paramref name="left"/> hand is back on its line.</summary>
    public bool WeaponOnLine(Entity e, bool left) => _dynamics.OnLine(e, left);

    /// <summary>How fast the weapon on <paramref name="left"/>'s side is moving off its pose (m/s; tests, debug).</summary>
    public Vector3 WeaponVelocityOf(Entity e, bool left) => _dynamics.VelocityOf(e, left);

    /// <summary>How far past the hand a guarding fighter's weapon blade reaches (m): 0 when bare-handed or the weapon has no
    /// melee blade. The guard puts the middle of this on the blow, not the hand.</summary>
    public float GuardBladeLength(Entity e) =>
        _weaponry.DefenderGuard(e) is { } g && g.Kind != WeaponKind.Unarmed ? _reach.MeleeLengthOf(g) : 0f;

    /// <summary>
    /// The sweep from <paramref name="from"/> to <paramref name="to"/> against the blade (hand out along the forearm, the
    /// weapon's length) of any guarding defender: where it crosses first, before <paramref name="beforeDistance"/> along the
    /// sweep, is a hit on that defender's weapon hand, so the parry sees the weapon met and not just the body behind it.
    /// </summary>
    public bool TryBladeContact(Entity e, IReadOnlyList<Entity> entities, Vector3D<double> from, Vector3D<double> to, float radius, float beforeDistance, out CharacterRayHit best)
    {
        best = default;
        float bestAlong = beforeDistance;
        bool found = false;
        // Measured from where the sweep starts.
        Vector3 p0 = Vector3.Zero, p1 = (to - from).ToFloat();
        var attackerCfg = ParrySystem.Config(e);
        float slack = attackerCfg.BladeContactSlack;
        var action = e.Has<CombatActionComponent>() ? e.Get<CombatActionComponent>() : default;
        // Striking with a free limb, the weapon in the other hand is not what hits.
        bool ownBlade = !FreeLimbStrikeSystem.Striking(e);
        foreach (var target in entities)
        {
            if (target == e || !SkeletonHierarchy.IsAlive(target) || !target.Has<CombatActionComponent>()) continue;
            // A weapon bound to the striker's own can't come in the way of its other limbs.
            if (target.Has<BindComponent>() && target.Get<BindComponent>() is { Armed: true } bind && bind.Opponent == e) continue;
            ref readonly var ta = ref target.Get<CombatActionComponent>();
            // Any wielded blade is solid: a guard's, and one mid-swing or at rest in the hand (two swords meeting phase through
            // each other otherwise).
            var guardW = _weaponry.DefenderGuard(target);
            if (guardW == null || guardW.Kind == WeaponKind.Unarmed) continue;
            float length = _reach.MeleeLengthOf(guardW);
            var cfg = ParrySystem.Config(target);
            if (length <= cfg.MinBladeContactLength) continue;
            string handName;
            Vector3 q0, q1;
            float reach = radius;
            if (_blades.TryBladeSegment(target, out var gripAt, out var tipAt, out var bladeRadius, out bool bladeLeft))
            {
                q0 = (gripAt - from).ToFloat(); q1 = (tipAt - from).ToFloat(); reach = MathF.Max(radius, bladeRadius);
                handName = bladeLeft ? cfg.LeftHandBone : cfg.RightHandBone;
            }
            else
            {
                // No drawn model yet: the blade is taken along the forearm from the hand.
                var node = _blocks.BlockNodeOf(target, ta);
                var held = _weaponry.CurrentWeapon(target);
                bool left = node != null ? CombatRules.LeftLimb(node.Limb) : held != null && CombatRules.CurrentAttack(held, ta) is { } swing ? CombatRules.LeftLimb(swing.Limb) : false;
                var bones = SkeletonHierarchy.BoneMap(target);
                handName = left ? cfg.LeftHandBone : cfg.RightHandBone;
                string armName = left ? cfg.LeftArmBone : cfg.RightArmBone;
                if (!bones.TryGetValue(handName, out var hand) || !bones.TryGetValue(armName, out var fore)
                    || !SkeletonHierarchy.IsAlive(hand) || !SkeletonHierarchy.IsAlive(fore)) continue;
                Vector3 h = (SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation() - from).ToFloat();
                Vector3 f = (SkeletonHierarchy.ComputeWorldMatrix(fore).GetTranslation() - from).ToFloat();
                Vector3 along = h - f;
                if (along.LengthSquared() < 1e-6f) continue;
                q0 = h; q1 = h + Vector3.Normalize(along) * length;
            }
            BlockMath.ClosestPoints(p0, p1, q0, q1, out var onSweep, out var onBlade);
            float distance = (onSweep - p0).Length();
            bool crossed = (onSweep - onBlade).Length() <= reach + radius + slack;
            // The whole attacker's blade counts, not just its tip's path: two blades cross anywhere along their length.
            if (!crossed && ownBlade && _blades.TryBladeSegment(e, out var ownGrip, out var ownTip, out float ownRadius, out _))
            {
                BlockMath.ClosestPoints((ownGrip - from).ToFloat(), (ownTip - from).ToFloat(), q0, q1, out var onOwn, out var onOther);
                if ((onOwn - onOther).Length() <= reach + ownRadius + slack) { crossed = true; onBlade = onOther; distance = 0f; }
            }
            if (!crossed || distance >= bestAlong) continue;
            // A beaten guard yields. Never replace a real body hit with a synthetic hand hit
            // or consume this swing just because the two weapons brushed each other.
            if (action.WonAgainst(target))
            {
                ref var swing = ref e.Get<CombatActionComponent>();
                swing.GuardError = MathF.Max(swing.GuardError, 0.65f);
                continue;
            }
            var def = _damage.ProfileOf(target)?.Find(handName);
            if (def == null) continue;
            Vector3 normal = Vector3.Normalize(p0 - p1 + new Vector3(1e-4f));
            best = new CharacterRayHit(target, handName, def, from + onBlade.ToDouble(), normal, distance);
            bestAlong = distance;
            found = true;
        }
        return found;
    }
}

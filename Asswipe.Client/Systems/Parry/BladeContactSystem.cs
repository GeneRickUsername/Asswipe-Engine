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
/// The weapons' physical bodies and blade contact: the spring profile of a fighter's weapon, the second-order weapon
/// offset and the sweep test against a guarding defender's blade. The weapon's spring body is fed each tick
/// (<see cref="FeedWeaponBody"/>), and a sweep checks the blade before the body behind it
/// (<see cref="TryBladeContact"/>). Tuned by <see cref="ParryConfigComponent"/>.
/// </summary>
public sealed class BladeContactSystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private BladeGeometrySystem _blades = default!;
    [Dependency] private BlockSystem _blocks = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private WeaponReachSystem _reach = default!;
    [Dependency] private WeaponDynamicsSystem _dynamics = default!;

    private readonly Dictionary<string, Entity> _clashBones = new(StringComparer.Ordinal);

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

    /// <summary>Gives the drawn blade its physics body (every tick): the knock and the bounce are the engine's.</summary>
    public void FeedWeaponBody(Entity e, CombatWeaponPrototype? w)
    {
        if (w == null || w.Kind == WeaponKind.Unarmed || !_blades.TryBladeSegment(e, out _, out var tip, out float radius, out bool left)) return;
        _dynamics.SetTip(e, left, WeaponSpringProfile.Of(w, 1f), tip.ToDouble(), w.MassKg, radius);
    }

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
        Vector3 p0 = from.ToFloat(), p1 = to.ToFloat();
        var attackerCfg = ParrySystem.Config(e);
        float slack = attackerCfg.BladeContactSlack;
        foreach (var target in entities)
        {
            if (target == e || !SkeletonHierarchy.IsAlive(target) || !target.Has<CombatActionComponent>()) continue;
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
                q0 = gripAt; q1 = tipAt; reach = MathF.Max(radius, bladeRadius);
                handName = bladeLeft ? cfg.LeftHandBone : cfg.RightHandBone;
                SkeletonHierarchy.BuildBoneNameMap(target, _clashBones);
            }
            else
            {
                // No drawn model yet: the blade is taken along the forearm from the hand.
                var node = _blocks.BlockNodeOf(target, ta);
                var held = _weaponry.CurrentWeapon(target);
                bool left = node != null ? CombatRules.LeftLimb(node.Limb) : held != null && CombatRules.CurrentAttack(held, ta) is { } swing ? CombatRules.LeftLimb(swing.Limb) : false;
                SkeletonHierarchy.BuildBoneNameMap(target, _clashBones);
                handName = left ? cfg.LeftHandBone : cfg.RightHandBone;
                string armName = left ? cfg.LeftArmBone : cfg.RightArmBone;
                if (!_clashBones.TryGetValue(handName, out var hand) || !_clashBones.TryGetValue(armName, out var fore)
                    || !SkeletonHierarchy.IsAlive(hand) || !SkeletonHierarchy.IsAlive(fore)) continue;
                Vector3 h = SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation().ToFloat();
                Vector3 f = SkeletonHierarchy.ComputeWorldMatrix(fore).GetTranslation().ToFloat();
                Vector3 along = h - f;
                if (along.LengthSquared() < 1e-6f) continue;
                q0 = h; q1 = h + Vector3.Normalize(along) * length;
            }
            BlockMath.ClosestPoints(p0, p1, q0, q1, out var onSweep, out var onBlade);
            float distance = (onSweep - p0).Length();
            bool crossed = (onSweep - onBlade).Length() <= reach + radius + slack;
            // The whole attacker's blade counts, not just its tip's path: two blades cross anywhere along their length.
            if (!crossed && _blades.TryBladeSegment(e, out var ownGrip, out var ownTip, out float ownRadius, out _))
            {
                BlockMath.ClosestPoints(ownGrip, ownTip, q0, q1, out var onOwn, out var onOther);
                if ((onOwn - onOther).Length() <= reach + ownRadius + slack) { crossed = true; onBlade = onOther; distance = 0f; }
            }
            if (!crossed) continue;
            if (distance >= bestAlong) continue;
            var def = _damage.ProfileOf(target)?.Find(handName);
            if (def == null) continue;
            Vector3 normal = Vector3.Normalize(p0 - p1 + new Vector3(1e-4f));
            best = new CharacterRayHit(target, handName, def, onBlade.ToDouble(), normal, distance);
            bestAlong = distance;
            found = true;
        }
        return found;
    }
}

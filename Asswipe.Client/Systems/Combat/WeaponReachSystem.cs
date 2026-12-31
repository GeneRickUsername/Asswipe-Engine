using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// How far a fighter and what it holds reach: the weapon's length past the hand, the arm length, the combat range (with
/// the buffer at which an attack is signalled) and the spacing range the AI keeps. Tuned by the rig's
/// <see cref="WeaponReachConfigComponent"/>.
/// </summary>
public sealed class WeaponReachSystem : EntitySystem
{
    [Dependency] private CombatWeaponrySystem _weaponry = default!;

    public static WeaponReachConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<WeaponReachConfigComponent>() ? e.Get<WeaponReachConfigComponent>() : new WeaponReachConfigComponent();

    /// <summary>How far past the hand a weapon reaches (none beyond a fist's own length for fists and kicks).</summary>
    public float WeaponLength(Entity e, CombatWeaponPrototype w, AttackLimb limb)
    {
        var cfg = Config(e);
        return limb is AttackLimb.FootL or AttackLimb.FootR || w.Kind == WeaponKind.Unarmed ? cfg.FistLength
            : MeleeLengthOf(w) is var len and > 0f ? len : MathF.Max(cfg.MinWeaponLength, w.Reach - cfg.HandToShoulderOffset);
    }

    /// <summary>How far the weapon's tip is past the hand (m), from its definition (its Edge socket or block rails); 0 for
    /// fists, claws, kicks and anything without a melee tip.</summary>
    public float MeleeLengthOf(CombatWeaponPrototype w) =>
        w.Kind == WeaponKind.Unarmed ? 0f : Proto.TryIndex<WeaponDefinitionPrototype>(w.ID)?.MeleeLength() ?? 0f;

    /// <summary>Arm length of <paramref name="e"/> (shoulder to hand, m), as measured from its rig; 0 when not measured.</summary>
    public static float ArmLengthOf(Entity e) =>
        e.Has<ActiveRagdollRigComponent>() ? e.Get<ActiveRagdollRigComponent>().ArmLength : 0f;

    /// <summary>
    /// How far <paramref name="e"/> can hit with <paramref name="w"/> (m from the shoulder): its arm length plus the
    /// weapon's length, plus the range buffer. Fists and claws are just the arm. Falls back to the weapon's authored reach
    /// when the rig has no measured arm yet.
    /// </summary>
    public float CombatReach(Entity e, CombatWeaponPrototype w)
    {
        float arm = ArmLengthOf(e);
        return (arm > 0f ? arm + MeleeLengthOf(w) : w.Reach) + Config(e).RangeBuffer;
    }

    /// <summary>How much farther than bare hands the weapon <paramref name="e"/> holds reaches (m).</summary>
    public float WeaponExtension(Entity e) => _weaponry.CurrentWeapon(e) is { } w ? MeleeLengthOf(w) : 0f;

    /// <summary>
    /// The maximum range of what <paramref name="e"/> holds (m): its arm length plus the weapon's length (fists and claws
    /// are the arm alone), without the range buffer. The AI spaces itself at this distance.
    /// </summary>
    public float WeaponRange(Entity e)
    {
        float arm = ArmLengthOf(e);
        if (arm <= 0f) arm = Config(e).DefaultArmLength;
        return arm + WeaponExtension(e);
    }
}

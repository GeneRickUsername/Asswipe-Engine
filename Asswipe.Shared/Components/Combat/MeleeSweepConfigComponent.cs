namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How a melee sweep tests for hits (authored in the entity prototype, <c>- type: MeleeSweepConfig</c>): the default sweep
/// radii, whether the sweep follows the rig's live bones, whether bare-handed blows hit by closing speed and the scales
/// that give them their damage, the limb radius scales, and the smallest blade and extra-shape radii. The values written
/// here are the fallbacks when a prototype leaves a field out; MeleeSweepSystem reads everything from the component.
/// </summary>
public struct MeleeSweepConfigComponent : IComponent
{
    /// <summary>Default sweep radius of an armed blow (m); a weapon's own SweepRadius overrides it.</summary>
    public float SweepRadius = 0.22f;
    /// <summary>Default sweep radius of a fist or foot (m); a weapon's own SweepRadius overrides it.</summary>
    public float UnarmedSweepRadius = 0.08f;
    /// <summary>Follow the limb where the rig's final-pose bones really are, instead of rebuilding the strike pose.</summary>
    public bool SweepFollowsBones = true;
    /// <summary>Bare-handed blows hit by closing speed (off: nominal speed).</summary>
    public bool UnarmedVelocityDamage = true;
    public float UnarmedMinDamageScale = 0.1f, UnarmedMaxDamageScale = 2.5f;
    /// <summary>Maximum armed contact speed as a multiple of authored swing speed, limiting discontinuities.</summary>
    public float MaxWeaponSpeedRatio = 2f;
    /// <summary>How much of the closing speed still counts when the collider's normal disagrees with the blow.</summary>
    public float GlanceNormalShare = 0.35f;
    /// <summary>How much of a bare-handed limb's length behind the fist/foot is swept (0 = whole limb, 0.5 = half).</summary>
    public float UnarmedRootMidShare = 0.5f, PoseRootMidShare = 0.5f;
    /// <summary>Radius scales of a bare-handed foot and of a knee, elbow, head, forearm or shin over the base sweep radius.</summary>
    public float FootRadiusScale = 1.75f, LimbRadiusScale = 1.4f;
    /// <summary>Least radius of a drawn blade's own hit shape and of any extra hit shape (m).</summary>
    public float MinBladeRadius = 0.06f, ExtraShapeMinRadius = 0.03f;
    /// <summary>How many recent sweep segments are kept.</summary>
    public int MaxSweepRecords = 64;
    /// <summary>Fallback cast: how far behind the chest it starts (m) and how far past the weapon's reach it ends (m).</summary>
    public float FallbackCastBack = 0.1f, FallbackReachPadding = 0.1f;
    /// <summary>Least nerve speed scale and least nominal/closing speed (m/s) used in the damage calculation.</summary>
    public float MinLimbSpeedScale = 0.05f, MinNominalSpeed = 0.5f;
    /// <summary>Bone prefixes/names that pick the broad foot/limb sweep radius, and the head for a headbutt.</summary>
    public string FootBonePrefix = "foot", HeadBone = "head", ForearmBonePrefix = "forearm", ShinBonePrefix = "shin";

    public MeleeSweepConfigComponent() { }
}

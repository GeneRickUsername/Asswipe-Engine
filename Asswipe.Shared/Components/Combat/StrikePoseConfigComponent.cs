using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Pose-strike picking (authored in the entity prototype, <c>- type: StrikePoseConfig</c>): how far from a strike's
/// authored distance the opponent may be for the strike to still count as made for it, the limb used to read sided vital
/// spots when matching the closest vital, the bones IK can steer, and the bone prefixes of a leg effector. The values
/// written here are the fallbacks when a prototype leaves a field out; StrikePoseSystem reads them from the component.
/// </summary>
public struct StrikePoseConfigComponent : IComponent
{
    /// <summary>How far (m) from a strike's distance the opponent may be for the strike to count as made for it.</summary>
    public float StrikeDistanceTolerance = 0.3f;
    /// <summary>The limb used to read sided vital spots when matching the closest vital.</summary>
    public AttackLimb ClosestVitalLimb = AttackLimb.HandR;
    /// <summary>Bones IK can move onto a target (the ends of the arm and leg chains).</summary>
    public string[] SteerableBones = { "hand.L", "hand.R", "foot.L", "foot.R" };
    /// <summary>Bone prefixes of a leg effector (a pose strike with only these is aimed at a leg spot).</summary>
    public string[] LegBonePrefixes = { "foot", "shin" };

    public StrikePoseConfigComponent() { }
}

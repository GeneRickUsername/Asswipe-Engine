namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How far a fighter reaches (authored in the entity prototype, <c>- type: WeaponReachConfig</c>): the buffer added to its
/// combat range, the arm length it counts as having before it is measured, and the weapon-length fallbacks. The values
/// written here are the fallbacks when a prototype leaves a field out; WeaponReachSystem reads everything from the component.
/// </summary>
public struct WeaponReachConfigComponent : IComponent
{
    /// <summary>Five feet (m) added to every fighter's combat range on top of arm length (+ weapon length): the distance at which an attack is signalled to its target and a defender reads a blow.</summary>
    public float RangeBuffer = 1.524f;
    /// <summary>Arm length a rig counts as having before its arms are measured (m).</summary>
    public float DefaultArmLength = 0.65f;
    /// <summary>How far past the hand a fist or kick reaches (m).</summary>
    public float FistLength = 0.08f;
    /// <summary>A weapon with no melee tip reaches its authored Reach minus this (m) past the hand, ...</summary>
    public float HandToShoulderOffset = 0.7f;
    /// <summary>... but never less than this (m).</summary>
    public float MinWeaponLength = 0.1f;

    public WeaponReachConfigComponent() { }
}

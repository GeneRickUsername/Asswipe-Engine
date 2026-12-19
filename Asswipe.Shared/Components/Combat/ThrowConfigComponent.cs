namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How a fighter throws a weapon and how it flies (authored in the entity prototype, <c>- type: ThrowConfig</c> on the
/// thrower): the windups, the speed bonus of a chained throw, where the projectile leaves the body, its gravity and sweep and
/// how the weapon's mass and sharpness turn into damage. The values written here are the fallbacks when a prototype leaves a
/// field out; CombatActionSystem and ThrowSystem read everything from the component.
/// </summary>
public struct ThrowConfigComponent : IComponent
{
    /// <summary>Seconds of windup before a throw is released, and before a throw chained from a strike.</summary>
    public float Windup = 0.16f, ChainedWindup = 0.06f;
    /// <summary>A chained throw leaves this much faster.</summary>
    public float ChainedSpeedBonus = 1.25f;
    /// <summary>Where the projectile leaves: this far up (m) and forward (m) from the feet, and this much lift (m/s) on top of the throw speed.</summary>
    public float ReleaseHeight = 1.4f, ReleaseForward = 0.4f, ReleaseLift = 1.2f;
    /// <summary>Gravity on the projectile (m/s2), the radius of its sweep (m), how long it flies at most (s) and how many landed ones are kept.</summary>
    public float Gravity = 9.81f, SweepRadius = 0.06f, MaxAge = 6f;
    public int MaxLanded = 16;
    /// <summary>A weapon this sharp or sharper cuts when thrown (and is at least this sharp), the least mass (kg) a throw swings, and the share of mass a non-throwing weapon throws with.</summary>
    public float SharpThreshold = 0.5f, MinMassKg = 0.05f, NonThrowableMassShare = 0.5f;

    public ThrowConfigComponent() { }
}

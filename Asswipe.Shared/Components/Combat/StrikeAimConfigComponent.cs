namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Strike targeting (authored in the entity prototype, <c>- type: StrikeAimConfig</c>): whether strikes bend onto a vital
/// spot, how far they may bend, how far past the limb's posed length they may reach, whether the spot locks in world space
/// and how much of a direct strike's travel still finds its aim. The values written here are the fallbacks when a prototype
/// leaves a field out; StrikeAimSystem reads everything from the component.
/// </summary>
public struct StrikeAimConfigComponent : IComponent
{
    /// <summary>Strike targeting on (off: strikes go where their poses put them).</summary>
    public bool StrikeTargeting = true;
    /// <summary>Most (m) the aim moves the striking fist or foot off the pose's own line.</summary>
    public float MaxAimShift = 0.35f;
    /// <summary>How far past the limb's posed length (share) the aim may reach.</summary>
    public float AimReachSlack = 1.05f;
    /// <summary>Opt into locking at move start. Otherwise only an evade locks this strike.</summary>
    public bool StrikeLock = false;
    /// <summary>Share of a direct strike's travel (no windup before it) over which it still finds its aim.</summary>
    public float DirectAimShare = 0.5f;
    /// <summary>How fast (1/s) the aim eases off when a strike is not aiming.</summary>
    public float AimReleaseRate = 6f;

    public StrikeAimConfigComponent() { }
}

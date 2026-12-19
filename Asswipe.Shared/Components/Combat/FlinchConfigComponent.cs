namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// The flinch spring a struck body shows (authored in the entity prototype, <c>- type: FlinchConfig</c>). The values written
/// here are the fallbacks when a prototype leaves a field out; FlinchSystem reads everything from the component.
/// </summary>
public struct FlinchConfigComponent : IComponent
{
    /// <summary>Spring frequency (Hz).</summary>
    public float Frequency = 4.5f;
    /// <summary>Spring damping ratio.</summary>
    public float Damping = 0.45f;
    /// <summary>Angular velocity (rad/s) per N·s of impulse (perpendicular lever), before the reaction's FlinchStrength.</summary>
    public float Gain = 0.7f;
    /// <summary>Seconds over which a hit's angular push is fed into the spring (a second hit adds to what the spring is doing).</summary>
    public float RampTime = 0.08f;
    /// <summary>How many bones up the chain from the struck one also flinch.</summary>
    public int ChainDepth = 3;
    /// <summary>Share of the push each parent bone gets relative to the one below it.</summary>
    public float ParentFalloff = 0.5f;
    /// <summary>Longest integration step (s); stiff springs are substepped to this at low frame rates.</summary>
    public float MaxSubstep = 0.008f;
    /// <summary>The raw spring is clamped to this multiple of the soft limit (a guard against runaway values only).</summary>
    public float HardLimitFactor = 3f;
    /// <summary>Cap on the number of (rig, bone) peaks the debug record keeps.</summary>
    public int MaxPeakRecords = 4096;

    public FlinchConfigComponent() { }
}

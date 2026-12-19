namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How a body stumbles when struck (authored in the entity prototype, <c>- type: StumbleConfig</c>): what it takes to be
/// stepped, how the blow pushes it, when it counts as caught, and how it trips. The values written here are the fallbacks
/// when a prototype leaves a field out; StumbleSystem reads everything from the component.
/// </summary>
public struct StumbleConfigComponent : IComponent
{
    /// <summary>Whether a blow to the body can send it stumbling at all.</summary>
    public bool HitStumble = true;
    /// <summary>Effective impulse (N·s) a blow needs to step the body.</summary>
    public float StumbleMinImpulse = 2f;
    /// <summary>Share of the blow the struck bone gets on top (a full share spun the trunk off its legs).</summary>
    public float HardHitLimbShare = 0.35f;
    /// <summary>The share for a blow to a leg (a full spin swept the struck leg out into the splits).</summary>
    public float LegHitLimbShare = 0.12f;
    /// <summary>How much of the legs' catching strength a launch-level blow takes away (0..1, scaled by how far past the knockdown line it is).</summary>
    public float HardStumbleWeakening = 0.4f;
    /// <summary>Head blows at least this share of a knockdown step the body back (lighter ones only snap the head and neck).</summary>
    public float HeadStumbleSeverity = 0.3f;
    /// <summary>The share for a blow to the head (a light head on a full share snapped the trunk back past saving).</summary>
    public float HeadHitLimbShare = 0.1f;
    /// <summary>Cap on the knockback speed (m/s), only a guard against bad data.</summary>
    public float MaxKnockbackSpeed = 8f;
    /// <summary>The Capture Point a standing body can still hold with its ankles and hips (m from over its feet): a blow that moves it less is a flinch, no step.</summary>
    public float FootingReach = 0.12f;
    /// <summary>The ragdoll stumble is on; off, the animated stagger takes these blows.</summary>
    public bool Stumble = true;
    /// <summary>Share of the blow's limb spin while stumbling (a full spin throws the legs off their steps).</summary>
    public float StumbleLimbImpactShare = 0f;
    /// <summary>Muscle at the start, scaled by legs x motor gain.</summary>
    public float StumbleMuscle = 0.9f;
    /// <summary>Pelvis upright servo (Balance) at the start, scaled by legs x motor gain.</summary>
    public float StumbleBalance = 1f;
    /// <summary>Caught: the centre of mass at rest over the feet this long (s).</summary>
    public float StumbleRestSeconds = 0.3f;
    /// <summary>... and not before this long into the stumble (s).</summary>
    public float StumbleMinSeconds = 0.3f;
    /// <summary>Recovery to the animated stance: the CoM slower than this (m/s) ...</summary>
    public float RecoverSpeed = 0.6f;
    /// <summary>... for this long (s).</summary>
    public float RecoverHoldSeconds = 0.15f;
    /// <summary>The bodies have this long (s) to appear after the blow before the stumble is called off.</summary>
    public float StumbleBodyGrace = 0.3f;
    /// <summary>Blend from the ragdoll back to animation once it has caught itself (s).</summary>
    public float StumbleRecoverySeconds = 0.35f;
    /// <summary>Tripping: how far ahead of a foot (m, along the way the body moves) something catches it.</summary>
    public float TripReach = 0.3f;
    /// <summary>... the height over the foot the ray runs (m).</summary>
    public float TripHeight = 0.12f;
    /// <summary>... how fast the hips must be moving (m/s).</summary>
    public float TripMinSpeed = 0.3f;
    /// <summary>... and the shove the upper body gets over it (m/s).</summary>
    public float TripTopple = 1.6f;

    public StumbleConfigComponent() { }
}

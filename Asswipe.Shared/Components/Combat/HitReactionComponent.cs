using Asswipe.Shared.Components.Movement;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How a character (player or enemy alike) reacts physically to hits. Thresholds are impulses in N·s after dividing by
/// <see cref="Stability"/>, plus the stagger (<see cref="Poise"/>) built up by recent hits, so a flurry of light blows can
/// still knock a character down. See <see cref="Asswipe.Shared.Combat.HitReactionRules"/> for the tiers.
/// </summary>
public struct HitReactionComponent : IComponent
{
    /// <summary>Divides incoming impulse (big squishy bugs ~0.6, armored brutes ~2).</summary>
    public float Stability;

    /// <summary>At or above: the hit limb/spine chain is simulated (partial ragdoll). Below: procedural flinch only.</summary>
    public float PartialThreshold;

    /// <summary>At or above: full active ragdoll (knockdown), then get up.</summary>
    public float KnockdownThreshold;

    /// <summary>At or above (or with the Launch flag): knockdown with near-zero muscle (flies, tumbles).</summary>
    public float LaunchThreshold;

    /// <summary>Scales flinch rotation (0 = never flinches).</summary>
    public float FlinchStrength;

    /// <summary>Largest flinch rotation per bone (degrees).</summary>
    public float MaxFlinchDegrees;

    /// <summary>Muscle right after a knockdown; recovers towards the rig's RagdollComponent.Muscle.</summary>
    public float KnockdownMuscle;

    /// <summary>Seconds lying still before getting up.</summary>
    public float GetUpDelay;

    /// <summary>
    /// Delayed ragdoll (Overgrowth, <i>Animation Bootcamp</i> 15:31): a lethal hit that is not a big blow leaves the body
    /// on its feet this long (s, +-40% at random), clutching the wound and buckling at the knees, before it goes limp. A
    /// second hit in that time drops it at once. 0 = limp at once.
    /// </summary>
    public float DeathDelay;

    /// <summary>Stagger lost per second.</summary>
    public float PoiseRecovery;

    /// <summary>Share of each hit's impulse that stays as stagger.</summary>
    public float PoiseBuildUp;

    [YamlIgnore] public float Poise;
    [YamlIgnore] public bool Dead;
    [YamlIgnore] public bool KnockedDown;
    /// <summary>Self-righting before the get-up (HitReactionSystem): seconds into it, its pose weight (0..1), the get-up
    /// it is working toward, and whether it is rolling over onto its front first.</summary>
    [YamlIgnore] public float RightingTime;
    [YamlIgnore] public float Righting;
    [YamlIgnore] public GetUpKind RightingKind;
    [YamlIgnore] public bool RightingRoll;
    /// <summary>Too weak to stand and trying anyway (HitReactionSystem's struggle): this try is a righting that sinks back
    /// unless the body has become able to stand; <see cref="StruggleRest"/> is the breather left before the next one.</summary>
    [YamlIgnore] public bool Struggling;
    [YamlIgnore] public float StruggleRest;
    /// <summary>Fighting to stay up (HitReactionSystem): seconds into the stumble (0 = not stumbling), the muscle it falls
    /// with if it loses, and the hips' standing height when it started.</summary>
    [YamlIgnore] public float StumbleTime;
    [YamlIgnore] public bool Stumbling;
    [YamlIgnore] public float StumbleFallMuscle;
    [YamlIgnore] public float StumbleHipHeight;
    /// <summary>
    /// Staggering on its feet (BalanceSystem): a blow hard enough to floor the body first sends it stumbling, stepping after
    /// its centre of mass, for up to <see cref="StaggerLeft"/> more seconds. It rights itself or falls; it can't fight
    /// meanwhile. <see cref="StaggerPush"/> is the push (m/s, world) still to be given to the balance.
    /// </summary>
    [YamlIgnore] public bool Staggering;
    [YamlIgnore] public float StaggerLeft;
    [YamlIgnore] public System.Numerics.Vector3 StaggerPush;
    [YamlIgnore] public float StaggerFallMuscle;
    /// <summary>A knockdown-level blow to the head that rang it instead of dropping the body (HitReactionSystem sets it,
    /// KnockoutSystem takes it with the hit's damage and makes it a woozy stretch that ends out cold).</summary>
    [YamlIgnore] public bool HeadRung;
    /// <summary>The stumble's push direction (world, across the ground), set by the blow.</summary>
    [YamlIgnore] public System.Numerics.Vector3 StumbleDirection;
    /// <summary>This stumble's length (s; 0 = HitReactionSystem.StumbleSeconds) and the blow's severity (its effective
    /// impulse over the knockdown threshold; 0 = not set).</summary>
    [YamlIgnore] public float StumbleDuration;
    [YamlIgnore] public float StumbleSeverity;
    /// <summary>Going over after a lost stumble, or tripped over something behind it; seconds since.</summary>
    [YamlIgnore] public bool Falling;
    [YamlIgnore] public bool Tripped;
    [YamlIgnore] public float TripTime;
    /// <summary>How much the arms reach out to catch the fall (0..1), and which way it is going (world).</summary>
    [YamlIgnore] public float Catch;
    [YamlIgnore] public System.Numerics.Vector3 CatchDirection;
    [YamlIgnore] public float StillTime;
    [YamlIgnore] public float DownTime;
    /// <summary>The rig's own RagdollComponent.Muscle, restored after getting up.</summary>
    [YamlIgnore] public float RestoreMuscle;
    [YamlIgnore] public float RestoreBalance;
    [YamlIgnore] public float RestorePoseMatch;
    /// <summary>Keeps a knocked-down character on the floor (pain, unconsciousness, a requested ragdoll): no getting up.</summary>
    [YamlIgnore] public bool HeldDown;
    /// <summary>Went limp with the ragdoll key: stays down until the key is pressed again.</summary>
    [YamlIgnore] public bool SelfRagdoll;
    /// <summary>Hit lethally and still standing (see <see cref="DeathDelay"/>): seconds left before the body goes limp.</summary>
    [YamlIgnore] public bool Dying;
    [YamlIgnore] public float DyingLeft;

    public HitReactionComponent()
    {
        Stability = 1f;
        PartialThreshold = 10f;
        KnockdownThreshold = 55f;
        LaunchThreshold = 120f;
        FlinchStrength = 1f;
        MaxFlinchDegrees = 28f;
        KnockdownMuscle = 0.15f;
        GetUpDelay = 1.0f;
        DeathDelay = 0.9f;
        PoiseRecovery = 25f;
        PoiseBuildUp = 0.5f;
        Poise = 0f;
        Dead = false;
        KnockedDown = false;
        StillTime = 0f;
        DownTime = 0f;
        RestoreMuscle = 0.6f;
        RestoreBalance = 0.5f;
        RestorePoseMatch = 0.7f;
    }
}

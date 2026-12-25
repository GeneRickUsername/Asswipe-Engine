namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Automatic defence (authored in the entity prototype, <c>- type: DefenseConfig</c>): the procedural block's spring, the
/// shin raise scale, how far in front the block meets the blow, the manual reaction share, and how the guard predicts and
/// leads the incoming blow's path. The values written here are the fallbacks when a prototype leaves a field out;
/// DefenseSystem and DefensePointSystem read everything from the component.
/// </summary>
public struct DefenseConfigComponent : IComponent
{
    /// <summary>Auto-defence spring (Hz at agility 1001) and damping.</summary>
    public float DefendFrequency = 7f, DefendDamping = 0.9f;
    /// <summary>How much longer a shin takes to come up than a forearm.</summary>
    public float CheckRaiseScale = 1.3f;
    /// <summary>How far (m) in front of the body the blocking forearm or shin meets the blow.</summary>
    public float BlockReach = 0.36f;
    /// <summary>Reaction time share when told to block (<see cref="CombatActionIntent.Block"/>).</summary>
    public float ManualBlockReaction = 0.5f;
    /// <summary>Seconds before a blow lands at which the guarding limb starts to go in (at agility 1001).</summary>
    public float InterceptLead = 0.09f;
    public float MissDistance = 0.46f;
    public float MissDelay = 0.24f;
    /// <summary>How fast (1/s) the guard's meeting point follows the blow's predicted line once the guard is coming up.</summary>
    public float DefendPointFollow = 18f;
    /// <summary>How far in front of the body (m) a weapon crosses the blow.</summary>
    public float BladeCrossNear = 0.7f, BladeCrossFar = 1.0f;
    /// <summary>How far along the swing (0 where the weapon is now, 1 where it ends) the guard goes to meet it.</summary>
    public float InterceptMid = 0.25f;
    /// <summary>The guard meets the attacker's blade no nearer its hand than this share of the blade.</summary>
    public float MeetOnBladeMin = 0.6f;
    /// <summary>How far through the strike's active window the blow reaches the guard's meeting point.</summary>
    public float ActiveContactShare = 0.4f;
    /// <summary>The same for a blade.</summary>
    public float ActiveBladeContactShare = 0.1f;
    /// <summary>How far ahead (s) the guard carries the attacker's drawn blade along its own motion, its clamp (s), and how far the grip leads relative to the tip.</summary>
    public float BladeLookAhead = 0.08f, BladeLookAheadMax = 0.3f, BladeGripAheadShare = 0.6f;
    /// <summary>Incoming blow arc (degrees either side of the attacker's facing) a defender reacts to.</summary>
    public float IncomingArcDegrees = 70f;
    /// <summary>Least speed scale and reaction slack used when timing the block.</summary>
    public float MinSpeedScale = 0.1f, ReactionSlack = 0.05f;
    /// <summary>Fallback guard raise time (s) when the guarding weapon has none.</summary>
    public float FallbackGuardRaise = 0.16f;
    /// <summary>Limb strength floor and the block-time factor when told to block.</summary>
    public float MinLimbStrength = 0.25f, ManualBlockTimeShare = 0.6f;
    /// <summary>Cooldown (s) before the same blow is tried again after a late block.</summary>
    public float LateBlockCooldown = 10f;
    /// <summary>Defend weight below which the height can still be repicked.</summary>
    public float RepickWeight = 0.5f;
    /// <summary>Height fallback (m) of a low blow with no predicted path and of a standing blow at the body.</summary>
    public float LowFallbackHeight = 0.6f;
    /// <summary>Share of the defender's left/right that the meeting point is offset by, and the least height (m) a low block meets at.</summary>
    public float SideOffset = 0.12f, MinLowMeetHeight = 0.35f;
    /// <summary>Bare-handed reach window (m) the guard meets a blow in, and the weapon 'crossing' threshold (m).</summary>
    public float BareReachNear = 0.22f, BareReachFar = 0.6f, CrossingThreshold = 0.05f;
    /// <summary>Reach of a thresholded blade cross, and the fallback windup length (s) when the attacker's graph is unknown.</summary>
    public float FallbackActiveLength = 0.2f;
    /// <summary>How long (s) past the signal's ETA the bind guard keeps holding.</summary>
    public float BindGrace = 0.6f;
    /// <summary>Least action rate (agility) used in timing calculations.</summary>
    public float MinRate = 0.1f;
    /// <summary>Blade-cross smoothing rate (1/s), the largest distance (m) it smooths over, and the least defend weight it smooths at.</summary>
    public float BladeCrossSmoothRate = 12f, SmoothMaxDistance = 1f, SmoothMinWeight = 0.02f;
    /// <summary>Defend weight above which the intercept stays raised, and the most it may rise to.</summary>
    public float InterceptRiseWeight = 0.2f, DefendWeightMax = 1.1f;
    /// <summary>Release spring frequency scale, damping, and the weight/velocity below which the guard counts as down.</summary>
    public float ReleaseFrequencyScale = 0.7f, ReleaseDamping = 1f, ReleaseStopWeight = 0.01f, ReleaseStopVelocity = 0.05f;
    /// <summary>Height (m) the guard steps up for a standing blow and the least height (m) a low block meets at.</summary>
    public float StandingBlowLift = 0.2f;
    /// <summary>Side offset (m) of the striking limb's root and deadzone (m) off centre for reading the aimed tip's side.</summary>
    public float BlowSideOffset = 0.18f, BlowSideDeadzone = 0.08f;
    /// <summary>Direction parts of the crossed guard blade: forward, up, and sideways toward the blow.</summary>
    public float BladeCrossForward = 0.7f, BladeCrossUp = 0.55f, BladeCrossSide = 0.6f;

    public DefenseConfigComponent() { }
}

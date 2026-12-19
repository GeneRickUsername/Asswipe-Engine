namespace Asswipe.Shared.Components.Movement;

/// <summary>
/// How a character probes for and works a ledge (authored in the entity prototype, <c>- type: LedgeProbeConfig</c>): the sizes
/// of the rays that find an edge, and the timings of hanging, shimmying and pulling up. The ledge heights themselves are on
/// <see cref="CombatMovementComponent"/>. The values written here are the fallbacks when a prototype leaves a field out;
/// LedgeMovementSystem reads everything from the component.
/// </summary>
public struct LedgeProbeConfigComponent : IComponent
{
    /// <summary>Seconds after letting go of a ledge before the hands catch one again.</summary>
    public float Cooldown = 0.45f;

    /// <summary>The face probe reaches this far (m) past the body radius, starts at least this high (m) and this far under the lowest ledge, and the face may lean this much (|normal . up|).</summary>
    public float ReachPastBody = 0.55f, FaceProbeMinHeight = 0.5f, FaceProbeDrop = 0.2f, MaxFaceNormalUp = 0.5f;
    /// <summary>The top probe starts this far (m) above the highest ledge and this far past the face, runs this much longer (m); a top counts when its normal . up is at least this.</summary>
    public float TopProbeMargin = 0.25f, TopProbeForward = 0.12f, TopSpanMargin = 0.15f, MinTopNormalUp = 0.7f;
    /// <summary>The lip check: the ray runs this far under the top (m) and this much past the face (m), and the lip's normal must line up with the face (dot).</summary>
    public float LipInset = 0.08f, LipRayExtra = 0.3f, MinLipNormalDot = 0.7f;
    /// <summary>Room above the lip (m), and room to stand on top: forward past the lip, up from the top, and the headroom (m).</summary>
    public float HeadroomHeight = 0.15f, StandForward = 0.35f, StandLift = 0.05f, StandHeadroom = 1.6f;

    /// <summary>Hanging: how far (m) from the face the body hangs, and how far under the hang height a ledge is a mantle (no hang).</summary>
    public float HangStandoff = 0.05f, MantleMargin = 0.35f;
    /// <summary>Letting go: the push away from the wall (m/s), and how long (s) into the hang it takes; the pull-up takes this long (s).</summary>
    public float LetGoSpeed = 1.2f, LetGoMinTime = 0.25f, PullUpMinTime = 0.2f;
    /// <summary>Shimmy: how far ahead (m) the edge must go on, how much its height may change (m), and the acceleration (m/s2).</summary>
    public float ShimmyLookahead = 0.35f, ShimmyTolerance = 0.25f, ShimmyAccel = 8f;
    /// <summary>The pull-up: the rise ends at this share of the climb, the move over the lip starts at this share, and the body clears the lip by this much (m).</summary>
    public float RiseEnd = 0.85f, OverStart = 0.35f, OverClearance = 0.1f;

    public LedgeProbeConfigComponent() { }
}

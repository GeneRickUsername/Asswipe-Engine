using Asswipe.Shared.Movement;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// How a rig looks running on a wall (authored in the entity prototype, <c>- type: WallRunPoseConfig</c>): the lean off the
/// wall, the in-plane pitch along the run, and the surveyor-wheel the feet run on. The values written here are the
/// fallbacks when a prototype leaves a field out; WallRunAnimationSystem reads everything from the component.
/// </summary>
public struct WallRunPoseConfigComponent : IComponent
{
    /// <summary>Lean spring: natural frequency (Hz) and damping ratio.</summary>
    public float LeanFrequency = 2.4f, LeanDamping = 0.75f;
    /// <summary>Coming off the wall the lean and the feet ease out slower than they came in (Hz, critically damped).</summary>
    public float LeanOutFrequency = 1.6f;
    /// <summary>The lean weight is clamped to 0..this (a little overshoot is allowed).</summary>
    public float MaxWeight = 1.1f;
    /// <summary>Spring settled below these (weight, velocity) once off the wall: the state is dropped.</summary>
    public float SettleWeight = 1e-3f, SettleVelocity = 1e-2f;
    /// <summary>Lean out from the wall about the hips (degrees): running along it, and going up it.</summary>
    public float SideLean = 28f, ClimbLean = 14f;
    /// <summary>Forward lean into a run along the wall (degrees).</summary>
    public float RunForwardLean = 10f;

    /// <summary>Most the body turns in the wall plane to point the pelvis up or down the run (degrees).</summary>
    public float PitchMax = 55f;
    /// <summary>Pitch spring on the wall (Hz, damping), and off it once the feet land (Hz, damping).</summary>
    public float PitchFrequency = 3f, PitchDamping = 0.9f, PitchOutFrequency = 2.5f, PitchOutDamping = 1f;
    /// <summary>In the air the pitch is held: its spring motion dies away at this rate (1/s).</summary>
    public float PitchAirHoldRate = 8f;
    /// <summary>Speed along the wall (m/s) under which the body does not pitch, and the pitch settles below these (degrees, deg/s).</summary>
    public float PitchMinSpeed = 0.3f, PitchSettleAngle = 0.05f, PitchSettleVelocity = 0.05f, PitchMinApplied = 0.01f;

    /// <summary>The face is found by a ray from this far up the body (m), up to <see cref="FaceRayLength"/> (m); with no hit the distance is <see cref="FallbackFaceDistance"/>.</summary>
    public float FaceRayHeight = 0.95f, FaceRayLength = 2f, FallbackFaceDistance = 0.6f;
    /// <summary>Hip height (m) is never taken below <see cref="HipFloor"/>; <see cref="HipFallback"/> when the rig has no hips.</summary>
    public float HipFloor = 0.2f, HipFallback = 0.9f;
    public string HipsBone = "hips";

    /// <summary>Feet: how far below the hips they land on the wall, the longest step (it grows with speed up to this, see WallGait), how far a swinging
    /// foot comes off the wall, how thick the foot is (its centre is held this far out of the face) and half the gap between the feet (m).</summary>
    public float FootDrop = 0.55f;
    public float Stride = WallGait.MaxStep;
    public float FootLift = 0.18f;
    public float FootThickness = 0.07f;
    public float FootHalfGap = 0.09f;
    /// <summary>Phase of the right foot behind the left (a cycle's fraction).</summary>
    public float FootRightPhase = 0.5f;
    /// <summary>Closest a hand may come to the wall face while wall running (m); IK pushes it out if the key puts it nearer.</summary>
    public float HandClearance = 0.1f;
    /// <summary>A hand this far (m) past the clearance is left to the key.</summary>
    public float HandReleaseMargin = 0.04f;
    /// <summary>Speed in the wall plane (m/s) under which the feet's run direction is straight down.</summary>
    public float RunMinSpeedSq = 0.04f;

    /// <summary>The end-effector bones the wall-run limbs are claimed on.</summary>
    public string FootLeftBone = "foot.L", FootRightBone = "foot.R", HandLeftBone = "hand.L", HandRightBone = "hand.R";

    public WallRunPoseConfigComponent() { }
}

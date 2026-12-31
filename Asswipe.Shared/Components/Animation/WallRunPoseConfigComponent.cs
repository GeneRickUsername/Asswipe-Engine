using Asswipe.Shared.Movement;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// How a rig looks running on a wall (authored in the entity prototype, <c>- type: WallRunPoseConfig</c>): the push that leans it off the
/// wall, and the surveyor-wheel the feet run on. The values written here are the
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
    /// <summary>The wall's push out from the face at full speed (m/s^2), running along it and going up it. The body leans
    /// off the wall by atan(push / gravity): 9.5 is 28 degrees and 4.5 is 14 at gravity 18.</summary>
    public float SidePush = 9.5f, ClimbPush = 4.5f;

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

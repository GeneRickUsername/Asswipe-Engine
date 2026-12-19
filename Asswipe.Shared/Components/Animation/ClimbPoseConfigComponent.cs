using System.Numerics;
using Asswipe.Shared.YAML;
using Asswipe.Shared.Prototypes.Animation;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// How a rig looks climbing a wall (authored in the entity prototype, <c>- type: ClimbPoseConfig</c>): the pose key under
/// the climbing limbs, the spring that blends it, and the surveyor-wheel the four limbs step on. The values written here
/// are the fallbacks when a prototype leaves a field out; ClimbAnimationSystem reads everything from the component.
/// </summary>
public struct ClimbPoseConfigComponent : IComponent
{
    /// <summary>The key blended under the limbs while climbing (arms up, body close in).</summary>
    public ProtoId<PosePrototype> HangPose = "Ledge_Hang";
    /// <summary>Weight of <see cref="HangPose"/> under the climbing limbs.</summary>
    public float HangWeight = 0.75f;
    /// <summary>Key spring: natural frequency (Hz) and damping ratio.</summary>
    public float Frequency = 4f;
    public float Damping = 0.8f;
    /// <summary>The spring weight is clamped to 0..this (a little overshoot is allowed).</summary>
    public float MaxWeight = 1.05f;
    /// <summary>Spring settled below these (weight, velocity) once the climb ends: the state is dropped.</summary>
    public float SettleWeight = 1e-3f, SettleVelocity = 1e-2f;

    /// <summary>Length of one hand or foot move (m) and how far a moving limb comes off the face (m).</summary>
    public float Step = 0.36f;
    public float Lift = 0.1f;
    /// <summary>Climb speed (m/s) at which the limbs lift fully off the face between steps.</summary>
    public float FullLiftSpeed = 0.4f;
    /// <summary>Climb speed squared below which the limbs keep their last direction.</summary>
    public float DirectionDeadzoneSq = 0.01f;
    /// <summary>Where the limbs hold, character space (+X left, +Y up), and how far off the face their centres are (m).</summary>
    public Vector2 HandRest = new(0.24f, 1.85f);
    public Vector2 FootRest = new(0.16f, 0.35f);
    public float HandOffFace = 0.05f, FootOffFace = 0.08f;
    /// <summary>Phase of each limb's step cycle: the left hand and right foot lead, the other pair half a cycle behind.</summary>
    public float HandLeftPhase = 0f, HandRightPhase = 0.5f, FootLeftPhase = 0.5f, FootRightPhase = 0f;

    /// <summary>The face is found by a ray from this far up the body (m) into the wall, up to <see cref="FaceRayLength"/> (m).</summary>
    public float FaceRayHeight = 1.0f;
    public float FaceRayLength = 1.5f;

    /// <summary>The end-effector bones the four climbing limbs are claimed on.</summary>
    public string HandLeftBone = "hand.L", HandRightBone = "hand.R", FootLeftBone = "foot.L", FootRightBone = "foot.R";

    public ClimbPoseConfigComponent() { }
}

using System.Numerics;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// How a rig looks hanging from and pulling up onto a ledge (authored in the entity prototype, <c>- type: LedgePoseConfig</c>):
/// the keys under it, the spring that catches the edge, and the surveyor-wheel the hands shimmy on. The values written
/// here are the fallbacks when a prototype leaves a field out; LedgeAnimationSystem reads everything from the component.
/// </summary>
public struct LedgePoseConfigComponent : IComponent
{
    /// <summary>The hang key, the jump key under the catch, and the key the pull-up hands over to.</summary>
    public ProtoId<PosePrototype> HangPose = "Ledge_Hang", JumpPose = "Jump_Up", CrouchPose = "Crouch";
    /// <summary>Hang key spring: natural frequency (Hz) and damping ratio (catching the edge eases in with a little give).</summary>
    public float HangFrequency = 4f, HangDamping = 0.6f;
    /// <summary>The spring weight is clamped to 0..this; a weight under <see cref="MinBlend"/> blends nothing and one under <see cref="SettleWeight"/> lets go.</summary>
    public float MaxWeight = 1.1f, MinBlend = 0.001f, SettleWeight = 1e-3f;
    /// <summary>Pull-up progress (0..1) the crouch key hands over from and over how long.</summary>
    public float CrouchStart = 0.3f, CrouchSpan = 0.6f;

    /// <summary>Half the distance between the hands on the edge (m) and the length of one hand step when shimmying.</summary>
    public float GripHalfWidth = 0.24f, ShimmyStep = 0.3f;
    /// <summary>How far a stepping hand lifts (m), the shimmy speed (m/s) at which it lifts fully, and where the hands hold relative to the edge (up, in).</summary>
    public float GripLift = 0.07f, FullLiftSpeed = 0.3f, GripRaise = 0.03f, GripForward = 0.03f;
    /// <summary>Phase of the right hand behind the left (a cycle's fraction).</summary>
    public float RightHandPhase = 0.5f;
    /// <summary>Pull-up progress the claims last until: the hands, and the feet against the wall.</summary>
    public float HandsUntil = 0.7f, FeetUntil = 0.32f;
    /// <summary>Pull-up progress the claims hand back to the pose from, and over how long: the hands, then the feet.</summary>
    public float HandBackStart = 0.45f, HandBackSpan = 0.25f, FootBackStart = 0.08f, FootBackSpan = 0.24f;
    /// <summary>Where the feet hang against the wall, relative to the edge (character space: +X left, +Y up, +Z into the wall).</summary>
    public Vector3 FootLeftOffset = new(0.14f, -1.35f, -0.12f), FootRightOffset = new(-0.14f, -1.42f, -0.12f);

    /// <summary>The end-effector bones the ledge limbs are claimed on.</summary>
    public string HandLeftBone = "hand.L", HandRightBone = "hand.R", FootLeftBone = "foot.L", FootRightBone = "foot.R";

    public LedgePoseConfigComponent() { }
}

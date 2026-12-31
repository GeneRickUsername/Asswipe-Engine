using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.IK;

/// <summary>
/// One IK chain of a rig (authored in the IK Constraints Editor). An authored chain holds no pole vector or bend hint
/// (a pose's effector can lend one at runtime, see <see cref="HasPole"/>): how its
/// middle joints bend comes from the joint constraints (a fixed-plane hinge bends about its own axis) and otherwise from
/// the pose the animation gives the chain this frame. Animations only drive the effector targets.
/// </summary>
public struct FabrikChainSpec
{
    /// <summary>Topmost bone of the chain. Empty = walk up <see cref="MaxChainLength"/> parents from the effector.</summary>
    public string SourceBone;
    public string EndEffectorBone;

    /// <summary>Most parent hops from the effector when resolving the chain (0 = up to 16). Ignored when
    /// <see cref="SourceBone"/> is set: the chain always runs up to the source bone.</summary>
    public int MaxChainLength;

    /// <summary>
    /// The source bone is where the chain hangs from and is held as posed: only the bones below it turn. A leg from the
    /// hips bends the thigh, shin and foot without swinging the pelvis (and with it the whole upper body); an arm from the
    /// chest leaves the chest to the torso chain. Off: the source bone turns with the chain too.
    /// </summary>
    public bool HoldSource;

    /// <summary>Joints in the resolved chain (0 until resolved).</summary>
    public readonly int ChainLength => ResolvedEntities?.Count ?? 0;

    /// <summary>Which solver runs: <see cref="IKSolverKind.Auto"/> = closed-form two-bone for 3-joint chains, FABRIK otherwise.</summary>
    public IKSolverKind Solver;

    /// <summary>
    /// Two-bone: the last metres before full extension where reach eases out (soft IK), so a limb reaching for a target at
    /// or past its length settles instead of popping straight and jittering. 0 = hard limit.
    /// </summary>
    public float SoftReach;

    /// <summary>Two-bone: keep both bones out of the rig's <see cref="FabrikChainSourceComponent.AvoidCapsules"/> (arms around the torso and head).</summary>
    public bool AvoidBody;

    /// <summary>Limb thickness (m) added to the avoided capsules' radii.</summary>
    public float LimbRadius;

    /// <summary>
    /// FABRIK: share a turn toward the target along the whole chain before solving (spines), instead of letting FABRIK put
    /// the bend next to the effector. Each joint takes an even part, held to its own limit.
    /// </summary>
    public bool DistributeBend;

    // ---- Full socket transform targets -------------------------------------------------------------------------

    /// <summary>
    /// When set (with <see cref="HasTargetRotation"/>), <see cref="TargetPosition"/> / <see cref="TargetRotation"/> are the
    /// world transform of a socket on the end effector (e.g. the grip point in the palm) rather than of the bone itself;
    /// the solver places the wrist so the socket lands on the target, oriented as asked.
    /// </summary>
    public bool TargetIsSocket;
    /// <summary>Keep the claimed contact frame rigid through the final wrist solve.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public bool RigidGrip;
    [YamlDotNet.Serialization.YamlIgnore] public bool SupportGrip;
    [YamlDotNet.Serialization.YamlIgnore] public Vector3D<double>? GripPole;
    /// <summary>Offset of the actual contact point when a claim uses a different socket on this bone.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public Vector3? ContactOffset;

    /// <summary>The effector's socket, in the effector bone's local space: position (m) and rotation.</summary>
    public Vector3 EffectorSocketPosition;
    public Quaternion EffectorSocketRotation;

    /// <summary>
    /// Most the effector may bend away from the bone before it (the wrist), in degrees; a target rotation past it is
    /// swung back to the limit and the socket then lands as close as that allows. 0 = unlimited.
    /// </summary>
    public float EffectorConeDegrees;

    public int Iterations;
    public float Tolerance;

    // Target transform data in world space
    public Vector3D<double> TargetPosition;

    /// <summary>World rotation for the end effector when <see cref="HasTargetRotation"/>; otherwise it keeps its local rotation.</summary>
    public Quaternion TargetRotation;
    public bool HasTargetRotation;

    /// <summary>
    /// World-space pole vector: when <see cref="HasPole"/>, the joint above the effector (elbow, knee) bends toward it. Set
    /// at runtime by whatever drives the chain (the Animation Editor from a pose's effector); never read from YAML.
    /// </summary>
    [YamlDotNet.Serialization.YamlIgnore] public Vector3D<double> PolePosition;
    [YamlDotNet.Serialization.YamlIgnore] public bool HasPole;

    /// <summary>
    /// Copies how a chain solves (solver, soft reach, body avoidance, effector socket and wrist limit)
    /// from an authored chain, leaving <paramref name="to"/>'s bones, target and iterations alone. Editors that build
    /// their own chains for a rig use it so their previews bend the way the game does.
    /// </summary>
    public static void CopyTuning(in FabrikChainSpec from, ref FabrikChainSpec to)
    {
        to.Solver = from.Solver;
        to.SoftReach = from.SoftReach;
        to.AvoidBody = from.AvoidBody;
        to.LimbRadius = from.LimbRadius;
        to.DistributeBend = from.DistributeBend;
        to.EffectorSocketPosition = from.EffectorSocketPosition;
        to.EffectorSocketRotation = from.EffectorSocketRotation;
        to.EffectorConeDegrees = from.EffectorConeDegrees;
    }

    /// <summary>True when the rig gives this chain's effector a socket, so callers can target it with a full transform.</summary>
    public readonly bool HasEffectorSocket => EffectorSocketRotation.LengthSquared() > 1e-8f;

    /// <summary>
    /// Secondary-IK weight given back to the animated pose, 0..1 (runtime, set by pose layers each frame). 0: the solver owns
    /// the chain (feet on the ground, grips). 1: the baked pose owns it and the chain is not solved at all (a roll, a flip, a
    /// jump tuck), so no target has to be dragged through the body mid-transition and last frame's solve never leaks into
    /// the pose. In between, the solved rotations are slerped back toward the animated ones by this amount.
    /// </summary>
    [YamlDotNet.Serialization.YamlIgnore] public float PoseLock;

    /// <summary>
    /// Set this frame by a layer that placed the target on purpose (grip sockets, clutching, attack contacts, turn steps);
    /// a claimed chain is always solved, whatever <see cref="PoseLock"/> says. Cleared before every rig's IkTargets stage.
    /// </summary>
    [YamlDotNet.Serialization.YamlIgnore] public bool Claimed;

    /// <summary>
    /// A chain for posing (the torso from the hips): nothing in game targets it, so it keeps the animated pose unless a layer
    /// claims it (<see cref="Claimed"/>). The Animation Editor solves it like any other chain to author poses with.
    /// </summary>
    public bool PoseOnly;

    /// <summary>The lock the solver applies: none for a claimed chain, full for an unclaimed <see cref="PoseOnly"/> one.</summary>
    public readonly float EffectiveLock => Claimed ? 0f : PoseOnly ? 1f : Math.Clamp(PoseLock, 0f, 1f);

    // Cached chain entities from Source/Root (0) to End-Effector (N-1), linked by ParentComponent.
    [YamlDotNet.Serialization.YamlIgnore] public bool IsResolved;
    [YamlDotNet.Serialization.YamlIgnore] public List<Entity> ResolvedEntities;
}


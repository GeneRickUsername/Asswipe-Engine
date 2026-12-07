using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.IK;

public struct FabrikChainSpec
{
    /// <summary>Topmost bone of the chain. Empty = walk up <see cref="MaxChainLength"/> parents from the effector.</summary>
    public string SourceBone;
    public string EndEffectorBone;

    /// <summary>Most parent hops from the effector when resolving the chain (0 = up to 16, or until <see cref="SourceBone"/>).</summary>
    public int MaxChainLength;

    /// <summary>Joints in the resolved chain (0 until resolved).</summary>
    public readonly int ChainLength => ResolvedEntities?.Count ?? 0;

    /// <summary>
    /// Direction the chain's middle joints bend toward, in the rig entity's local space (e.g. [0, 0, -1] so elbows point
    /// back on a +Z-facing character, [0, 0, 1] so knees point forward). Zero keeps whatever bend plane the pose has.
    /// </summary>
    public Vector3 PoleDirection;

    /// <summary>
    /// Rig-local bend direction used instead of <see cref="PoleDirection"/> as the limb lines up with the pole (where the
    /// pole stops giving a direction): e.g. knees forward, but up when the foot kicks straight forward; elbows back, but
    /// down when the hand reaches straight back. The two are blended smoothly, so the bend plane never flips.
    /// </summary>
    public Vector3 PoleFallback;

    /// <summary>
    /// Two-bone chains without a pole: the rig-local axis the middle joint flexes about (knees: [1, 0, 0], the pelvis's
    /// side axis). Unlike a pole it never runs out of direction when the limb points along it in normal use, and it keeps the
    /// knee bending forward however far the foot goes up, forward or back. Zero = the joint's hinge axis as last posed.
    /// </summary>
    public Vector3 BendAxis;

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

    // ---- Full socket transform targets -------------------------------------------------------------------------

    /// <summary>
    /// When set (with <see cref="HasTargetRotation"/>), <see cref="TargetPosition"/> / <see cref="TargetRotation"/> are the
    /// world transform of a socket on the end effector (e.g. the grip point in the palm) rather than of the bone itself;
    /// the solver places the wrist so the socket lands on the target, oriented as asked.
    /// </summary>
    public bool TargetIsSocket;

    /// <summary>The effector's socket, in the effector bone's local space: position (m) and rotation.</summary>
    public Vector3 EffectorSocketPosition;
    public Quaternion EffectorSocketRotation;

    /// <summary>
    /// Most the effector may bend away from the bone before it (the wrist), in degrees; a target rotation past it is
    /// swung back to the limit and the socket then lands as close as that allows. 0 = unlimited.
    /// </summary>
    public float EffectorConeDegrees;

    /// <summary>
    /// A direction in the effector's local space (e.g. the back of the forearm as seen from the hand) that, rotated by the
    /// target rotation, pulls the pole with weight <see cref="PoleFromEffectorWeight"/>: turning the hand palm-up then
    /// brings the elbow in, as it would on a person, so the wrist does not have to twist.
    /// </summary>
    public Vector3 PoleFromEffector;
    public float PoleFromEffectorWeight;

    public int Iterations;
    public float Tolerance;

    // Target transform data in world space
    public Vector3D<double> TargetPosition;

    /// <summary>World rotation for the end effector when <see cref="HasTargetRotation"/>; otherwise it keeps its local rotation.</summary>
    public Quaternion TargetRotation;
    public bool HasTargetRotation;

    /// <summary>
    /// Copies how a chain solves (pole, bend axis, solver, soft reach, body avoidance, effector socket and wrist limit)
    /// from an authored chain, leaving <paramref name="to"/>'s bones, target and iterations alone. Editors that build
    /// their own chains for a rig use it so their previews bend the way the game does.
    /// </summary>
    public static void CopyTuning(in FabrikChainSpec from, ref FabrikChainSpec to)
    {
        to.PoleDirection = from.PoleDirection;
        to.PoleFallback = from.PoleFallback;
        to.BendAxis = from.BendAxis;
        to.Solver = from.Solver;
        to.SoftReach = from.SoftReach;
        to.AvoidBody = from.AvoidBody;
        to.LimbRadius = from.LimbRadius;
        to.EffectorSocketPosition = from.EffectorSocketPosition;
        to.EffectorSocketRotation = from.EffectorSocketRotation;
        to.EffectorConeDegrees = from.EffectorConeDegrees;
        to.PoleFromEffector = from.PoleFromEffector;
        to.PoleFromEffectorWeight = from.PoleFromEffectorWeight;
    }

    /// <summary>True when the rig gives this chain's effector a socket, so callers can target it with a full transform.</summary>
    public readonly bool HasEffectorSocket => EffectorSocketRotation.LengthSquared() > 1e-8f;

    // Cached chain entities from Source/Root (0) to End-Effector (N-1), linked by ParentComponent.
    [YamlDotNet.Serialization.YamlIgnore] public bool IsResolved;
    /// <summary>Last frame's body-avoidance turn of the bend plane (radians), so the limb keeps to the side it was on.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public float AvoidTurn;
    [YamlDotNet.Serialization.YamlIgnore] public List<Entity> ResolvedEntities;
}


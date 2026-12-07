using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.IK;

public enum GaitLimbRole : byte
{
    LeftFoot,
    RightFoot,
    LeftHand,
    RightHand
}

public struct ProceduralGaitLimbData
{
    public GaitLimbRole Role;
    public string EndEffectorBone;
    public float PhaseOffset;      // 0 = in-phase, 0.5 = alternating (e.g., left/right stride)
    public float StrideLength;     // Forward/back excursion in meters
    public float StrideHeight;     // Lift height during swing arc in meters
    public float LateralOffset;    // Left/right hip or shoulder offset
    public Vector3 RestLocalOffset;
}

public struct ProceduralLocomotionComponent : IComponent
{
    public float CycleSpeed;       // Cycles per second (0 when idle)
    public float CurrentPhase;     // [0..1)
    public Vector3 MoveDirection;  // Normalized horizontal movement direction
    public float MoveSpeed;        // Current ground speed
    public List<ProceduralGaitLimbData> Limbs;
}
public struct FabrikChainSpec
{
    /// <summary>Topmost bone of the chain. Empty = walk up <see cref="MaxChainLength"/> parents from the effector.</summary>
    public string SourceBone;
    public string EndEffectorBone;

    /// <summary>Most parent hops from the effector when resolving the chain (0 = up to 16, or until <see cref="SourceBone"/>).</summary>
    public int MaxChainLength;

    /// <summary>Joints in the resolved chain (0 until resolved).</summary>
    public readonly int ChainLength => ResolvedEntities?.Count ?? 0;

    public int Iterations;
    public float Tolerance;

    // Target transform data in world space
    public Vector3D<double> TargetPosition;

    /// <summary>World rotation for the end effector when <see cref="HasTargetRotation"/>; otherwise it keeps its local rotation.</summary>
    public Quaternion TargetRotation;
    public bool HasTargetRotation;

    // Cached chain entities from Source/Root (0) to End-Effector (N-1), linked by ParentComponent.
    [YamlDotNet.Serialization.YamlIgnore] public bool IsResolved;
    [YamlDotNet.Serialization.YamlIgnore] public List<Entity> ResolvedEntities;
}

public struct FabrikChainSourceComponent : IComponent
{
    public List<FabrikChainSpec> Chains;
}

public enum IKConstraintType
{
    None,
    Hinge, // Revolute joint (e.g., Knee / Elbow)
    Cone   // Ball-and-socket constraint (e.g., Shoulder / Hip)
}

public struct IKJointConstraintComponent : IComponent
{
    public IKConstraintType Type;

    // Cone Constraint Parameters
    public float MaxAngleDegrees;   // Max deflection from parent direction, degrees (e.g. 45)

    // Hinge Constraint Parameters
    public Vector3 HingeAxis;       // Axis in the joint bone's local space (rotated to world by the bone's pre-solve world rotation)
    public float MinAngleDegrees;   // Min limit, degrees (e.g. 0)
    public float MaxHingeAngleDegrees; // Max limit, degrees (e.g. 140)
}
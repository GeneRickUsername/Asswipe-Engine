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
    public string SourceBone;
    public string EndEffectorBone;
    public readonly int ChainLength => ResolvedEntities.Count;
    public int Iterations;
    public float Tolerance;

    // Target transform data in world space
    public Vector3D<double> TargetPosition;
    public Quaternion TargetRotation;
    public bool HasTargetRotation;

    // Cached chain entities from Source/Root (0) to End-Effector (N-1)
    public bool IsResolved;
    public List<Entity> ResolvedEntities;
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
    public float MaxAngleDegrees;   // Max deflection from parent direction (e.g., 45Ã‚Â°)

    // Hinge Constraint Parameters
    public Vector3 HingeAxis;       // Local axis allowed to rotate around (e.g., Vector3.UnitX)
    public float MinAngleDegrees;   // Min limit (e.g., 0Ã‚Â°)
    public float MaxHingeAngleDegrees; // Max limit (e.g., 140Ã‚Â°)
}
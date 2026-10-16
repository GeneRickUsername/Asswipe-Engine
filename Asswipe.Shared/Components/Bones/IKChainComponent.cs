using System.Numerics;

using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Bones;

public struct IKChainComponent : IComponent
{
    public Entity TargetEntity;     // Entity the chain tries to touch
    public Vector3 TargetPosition;  // Fallback world target if TargetEntity is null
    public int ChainLength;         // Number of bones back to root (e.g., 3 for Shoulder -> Elbow -> Wrist)
    public int Iterations;          // Max FABRIK passes per frame (e.g., 10)
    public float Tolerance;         // Distance threshold to stop early (e.g., 0.001f)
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
    public float MaxAngleDegrees;   // Max deflection from parent direction (e.g., 45Â°)

    // Hinge Constraint Parameters
    public Vector3 HingeAxis;       // Local axis allowed to rotate around (e.g., Vector3.UnitX)
    public float MinAngleDegrees;   // Min limit (e.g., 0Â°)
    public float MaxHingeAngleDegrees; // Max limit (e.g., 140Â°)
}

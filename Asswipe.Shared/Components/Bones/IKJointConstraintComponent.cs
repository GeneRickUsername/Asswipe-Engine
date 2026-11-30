using System.Numerics;
using Arch.Core;

namespace Asswipe.Shared.Components.Bones;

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


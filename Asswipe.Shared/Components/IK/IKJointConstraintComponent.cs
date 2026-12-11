using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.IK;

public struct IKJointConstraintComponent : IComponent
{
    public IKConstraintType Type;

    // Cone Constraint Parameters
    public float MaxAngleDegrees;   // Max deflection from parent direction, degrees (e.g. 45)

    // Hinge Constraint Parameters
    public Vector3 HingeAxis;       // Axis in the joint bone's local space (rotated to world by the bone's pre-solve world rotation)
    public float MinAngleDegrees;   // Min limit, degrees (e.g. 0)
    public float MaxHingeAngleDegrees; // Max limit, degrees (e.g. 140)

    /// <summary>Hinge only: limit bend amount and side but let the bend plane turn with the limb (elbows).</summary>
    public bool AllowTwist;

    // Anatomical joints (Pivot, Saddle, Condyloid, Plane, BallAndSocket): ranges in the joint's rest frame, degrees.
    // Swing about the bone's X axis (a positive angle turns the bone's +Y toward its +Z) and about its Z axis (a positive
    // angle turns +Y toward -X); twist about the bone's own +Y. Min values are zero or negative, max values zero or positive.
    public float SwingXMinDegrees;
    public float SwingXMaxDegrees;
    public float SwingZMinDegrees;
    public float SwingZMaxDegrees;
    public float TwistMinDegrees;
    public float TwistMaxDegrees;
}


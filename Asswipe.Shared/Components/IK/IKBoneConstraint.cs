using System.Numerics;

namespace Asswipe.Shared.Components.IK;

/// <summary>An <see cref="IKJointConstraintComponent"/> addressed by bone name (see <see cref="FabrikChainSourceComponent.Constraints"/>).</summary>
public struct IKBoneConstraint
{
    public string BoneName;
    public IKConstraintType Type;
    public float MaxAngleDegrees;
    public Vector3 HingeAxis;
    public float MinAngleDegrees;
    public float MaxHingeAngleDegrees;
    public bool AllowTwist;

    public readonly IKJointConstraintComponent ToComponent() => new()
    {
        Type = Type,
        MaxAngleDegrees = MaxAngleDegrees,
        HingeAxis = HingeAxis,
        MinAngleDegrees = MinAngleDegrees,
        MaxHingeAngleDegrees = MaxHingeAngleDegrees,
        AllowTwist = AllowTwist
    };
}

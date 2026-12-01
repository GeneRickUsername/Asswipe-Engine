using System.Numerics;

namespace Asswipe.Shared.Components.Bones;

public struct IKConstraintData
{
    public string BoneName;
    public IKConstraintType Type;
    public Vector3 HingeAxis;
    public float MinAngle;
    public float MaxAngle;
}


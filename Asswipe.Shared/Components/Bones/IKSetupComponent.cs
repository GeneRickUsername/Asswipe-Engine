using System.Numerics;

using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Bones;

public struct IKChainData
{
    public string EndEffectorBone;
    public int ChainLength;
    public string TargetEntityName;
}

public struct IKConstraintData
{
    public string BoneName;
    public IKConstraintType Type;
    public Vector3 HingeAxis;
    public float MinAngle;
    public float MaxAngle;
}

public struct IKSetupComponent : IComponent
{
    public List<IKChainData> Chains;
    public List<IKConstraintData> Constraints;
}

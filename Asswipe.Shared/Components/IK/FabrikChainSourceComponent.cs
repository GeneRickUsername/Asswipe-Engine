using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.IK;

public struct FabrikChainSourceComponent : IComponent
{
    public List<FabrikChainSpec> Chains;

    /// <summary>
    /// Joint limits by bone name, for rigs whose bones are spawned at runtime (so a prototype can't put an
    /// <see cref="IKJointConstraintComponent"/> on them). An <see cref="IKJointConstraintComponent"/> on the bone itself wins.
    /// A limit on bone B constrains the segment B -> child against parent -> B, so it only applies to joints in the
    /// middle of a chain (knee, elbow), not to the chain's first bone or its end effector.
    /// </summary>
    public List<IKBoneConstraint> Constraints;
}

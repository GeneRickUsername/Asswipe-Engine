using System.Numerics;
using Asswipe.Engine;

namespace Asswipe.Shared.Components.Bones;

public struct IKSetupComponent : IComponent
{
    public List<IKChainData> Chains;
    public List<IKConstraintData> Constraints;
}


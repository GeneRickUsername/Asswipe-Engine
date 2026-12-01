using System.Numerics;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Bones;

public struct IKChainData
{
    public string EndEffectorBone;
    public int ChainLength;
    public ProtoId<EntityPrototype>? TargetPrototype;
    public Vector3 FallbackTargetPosition;
}

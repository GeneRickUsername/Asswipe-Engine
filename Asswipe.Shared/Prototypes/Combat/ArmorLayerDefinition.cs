using System.Numerics;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

public sealed class ArmorLayerDefinition
{
    public ProtoId<ArmorMaterialPrototype> Material = default;
    public float ThicknessMm = 2f;
}


using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Prototypes.Combat;

public sealed class ArmorLayerDefinition
{
    public ProtoId<ArmorMaterialPrototype> Material = default;
    public float ThicknessMm = 2f;
}


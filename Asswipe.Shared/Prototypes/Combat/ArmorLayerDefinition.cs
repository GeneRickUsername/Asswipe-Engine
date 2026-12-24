using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Prototypes.Combat;

public sealed class ArmorLayerDefinition
{
    public ProtoId<LayerMaterialPrototype> Material = default;
    public float ThicknessMm = 2f;

    /// <summary>Share (0..1) of the layer that is gaps, and the area of one gap (mm²), like the rings of mail. A hit no bigger than a gap may miss the layer.</summary>
    public float Porosity, GapMm2;

    public ArmorLayerDefinition Clone() => (ArmorLayerDefinition)MemberwiseClone();
}


using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>One layer of a <see cref="BodyPartPrototype"/>.</summary>
public sealed class BodyLayer
{
    public ProtoId<LayerMaterialPrototype> Material;
    public float Mm = 1f;
    /// <summary>The harm it can take in all. A worn layer resists and takes less.</summary>
    public float Integrity = 20f;

    /// <summary>Share (0..1) of the layer that is gaps, and the area of one gap (mm²). A hit no bigger than a gap may miss the layer.</summary>
    public float Porosity, GapMm2;

    /// <summary>Ids of the organs behind it.</summary>
    public List<string> Holds = [];
}

using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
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

    /// <summary>For a shell that is only on one side: where it faces, in the bone's frame, and how far (degrees) around that it reaches.</summary>
    public Vector3 Normal = Vector3.UnitZ;
    public float CoverageDegrees = 180f;
    /// <summary>Slope (degrees) on top of the hit's own, for shots that may skip off a hard layer.</summary>
    public float AngleDegrees;

    /// <summary>Whether it is there for a hit on this side (bone frame). Zero: any side.</summary>
    public bool Covers(Vector3 side) => CoverageDegrees >= 179.9f || side == Vector3.Zero || ArmorPlateDefinition.InCone(side, Normal, CoverageDegrees);

    /// <summary>Ids of the organs behind it.</summary>
    public List<string> Holds = [];
}

using System.Numerics;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// A KSP-style modular armor harness assembled from individual plates, shapes, and armor pieces stuck directly onto
/// character bones (torso, limbs, head, shoulders) or stacked onto other plates. Each entry rides its assigned
/// <see cref="ArmorHarnessPart.Bone"/> via <see cref="ArmorPieceComponent"/>.
/// Saved in <c>Assets/Prototypes/Armor/Harnesses/&lt;id&gt;.yml</c>.
/// </summary>
public sealed class ArmorHarnessPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public ProtoId<EntityPrototype> Skeleton { get; set; } = "PlayerEntity";
    public List<ArmorHarnessPart> Parts { get; set; } = new();
}

/// <summary>
/// One piece or stacked plate in an <see cref="ArmorHarnessPrototype"/>.
/// Either references an existing <see cref="PieceId"/> entity prototype, or carries inline <see cref="Panels"/>
/// stamped from the KSP Armor Builder shape palette.
/// </summary>
public sealed class ArmorHarnessPart
{
    public string Name { get; set; } = "Plate";
    /// <summary>Optional existing entity prototype ID (with ArmorPiece / LoadMesh). Empty for custom stamped shapes.</summary>
    public string PieceId { get; set; } = string.Empty;
    /// <summary>Template shape tag (e.g. "FlatPlate", "ChestPlate", "Pauldron", "LimbGuard", "Gorget", "Pouch", "ShieldNode").</summary>
    public string Shape { get; set; } = "FlatPlate";
    /// <summary>Skeleton bone this part rides (e.g. "chest", "UpperArm.L", "Thigh.R", "head").</summary>
    public string Bone { get; set; } = "chest";
    /// <summary>Offset in the bone's local frame (m).</summary>
    public Vector3 Offset { get; set; } = Vector3.Zero;
    /// <summary>Orientation in the bone's local frame.</summary>
    public Quaternion Rotation { get; set; } = Quaternion.Identity;
    /// <summary>Per-axis scale applied to the piece and its panels.</summary>
    public Vector3 Scale { get; set; } = Vector3.One;
    /// <summary>Optional symmetry pair group (> 0 links a mirrored L/R pair in the KSP Armor Builder).</summary>
    public int SymmetryGroup { get; set; }
    /// <summary>Inline armor panels when stamped from a shape template (or overriding a piece's panels).</summary>
    public List<ArmorPanelDefinition> Panels { get; set; } = new();

    public Quaternion SafeRotation => Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(Rotation) : Quaternion.Identity;
}

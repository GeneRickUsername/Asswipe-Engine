using System.Numerics;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// The armor worn by one character type (<c>- type: armorProfile</c>), authored in Editor Selector > Armor Editor.
///
/// <para>Each <see cref="ArmorPlateDefinition"/> sits on a bone collider (by bone name, or on every collider of its
/// <see cref="ArmorPlateDefinition.Zones"/>) and covers a cone of the collider's surface around
/// <see cref="ArmorPlateDefinition.Normal"/>. A hit point whose outward normal falls inside that cone is behind the plate.
/// Plates stack outermost first (<see cref="ArmorPlateDefinition.Order"/>), and each plate stacks its own layers.</para>
/// </summary>
public sealed class ArmorProfilePrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Entity prototype the armor was authored on (the editor opens it by default).</summary>
    public ProtoId<EntityPrototype> Skeleton = default;

    public List<ArmorPlateDefinition> Plates = new();
}

public sealed class ArmorPlateDefinition
{
    public string Name = "Plate";

    /// <summary>Bone whose collider carries the plate. Empty: every collider in <see cref="Zones"/>.</summary>
    public string Bone = string.Empty;

    /// <summary>Hit zones covered when <see cref="Bone"/> is empty (e.g. both forearms as one bracer entry).</summary>
    public List<HitZone> Zones = new();

    /// <summary>Plate facing, in the bone's rotation frame (e.g. +Z for a breastplate on a +Z-forward rig).</summary>
    public Vector3 Normal = Vector3.UnitZ;

    /// <summary>Half-angle (degrees) of the covered cone around <see cref="Normal"/>. 180 wraps the whole collider.</summary>
    public float CoverageDegrees = 70f;

    /// <summary>Extra slope (degrees) the plate adds to every hit's obliquity (sloped/curved plates deflect more).</summary>
    public float AngleDegrees = 0f;

    /// <summary>Higher is further out. Overlapping plates are resolved outermost first.</summary>
    public int Order = 0;

    /// <summary>Layers, outermost first.</summary>
    public List<ArmorLayerDefinition> Layers = new();

    public bool Covers(string bone, HitZone zone) =>
        Bone.Length > 0 ? string.Equals(Bone, bone, StringComparison.Ordinal) : Zones.Contains(zone);

    /// <summary>True when an outward surface normal (bone frame) lies inside the covered cone.</summary>
    public bool CoversNormal(Vector3 localNormal)
    {
        if (CoverageDegrees >= 179.9f) return true;
        Vector3 n = Normal.LengthSquared() > 1e-8f ? Vector3.Normalize(Normal) : Vector3.UnitZ;
        float cos = Vector3.Dot(Vector3.Normalize(localNormal), n);
        return cos >= MathF.Cos(CoverageDegrees * MathF.PI / 180f);
    }

    public float TotalThicknessMm => Layers.Sum(l => l.ThicknessMm);
}

public sealed class ArmorLayerDefinition
{
    public ProtoId<ArmorMaterialPrototype> Material = default;
    public float ThicknessMm = 2f;
}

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



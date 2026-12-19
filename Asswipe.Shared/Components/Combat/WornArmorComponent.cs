using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>The armor pieces a character is wearing (runtime; filled by ArmorPieceSystem.Equip and inventories).</summary>
public struct WornArmorComponent : IComponent
{
    [YamlIgnore] public List<Entity> Pieces;
    public WornArmorComponent() { Pieces = new List<Entity>(); }
}


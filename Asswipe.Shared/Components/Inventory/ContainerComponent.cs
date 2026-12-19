using System.Numerics;
using Arch.Core;
using Asswipe.Shared.Prototypes.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>
/// Item slots on an entity (<c>- type: Container</c>): a belt, a bandolier, a backpack. Usually on an armor piece, so the
/// slots ride where the piece is worn. Each slot is a socket in the entity's own frame (the piece frame for a piece:
/// +X left, +Y up, +Z out). Authored in Editor Selector > Inventory Editor; filled by an InventoryPrototype.
/// </summary>
public struct ContainerComponent : IComponent
{
    public List<ContainerSlot> Slots;

    public ContainerComponent()
    {
        Slots = new List<ContainerSlot>();
    }
}



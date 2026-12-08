using Asswipe.Shared.Prototypes.Inventory;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>
/// Dresses the entity from an <see cref="InventoryPrototype"/> when it spawns (<c>- type: LoadInventory</c>): its armor
/// pieces are worn at the inventory's sockets and the items are put in their container slots. The component only names
/// the inventory; what was spawned for it is tracked by the client's InventorySystem.
/// </summary>
public struct LoadInventoryComponent : IComponent
{
    public ProtoId<InventoryPrototype> Inventory;

    public LoadInventoryComponent()
    {
        Inventory = default;
    }
}

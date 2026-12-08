using Asswipe.Shared.Prototypes.Inventory;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>
/// The kit a character spawns with (<c>- type: LoadKit</c>, <c>inventory: PlayerKit</c>): an <see cref="InventoryPrototype"/>
/// whose armor pieces are worn at their sockets and whose weapons and items go into their container slots (weapons also
/// join the Loadout, drawn from those slots).
///
/// <para>Applied by the client's InventorySystem: right after <c>MapSystem.SpawnCharacter</c> (single player and map
/// spawns raise <see cref="Asswipe.Shared.Maps.CharacterSpawnedEvent"/>), and for an entity that gets the component any
/// other way, once its skeleton is up. Applied once per kit id; changing the id at runtime re-dresses the entity. The
/// component only names the kit; what was spawned for it is tracked by InventorySystem.</para>
///
/// Replaces the earlier <c>LoadInventory</c> component (same field, same YAML key).
/// </summary>
public struct LoadKitComponent : IComponent
{
    public ProtoId<InventoryPrototype> Inventory;

    public LoadKitComponent()
    {
        Inventory = default;
    }
}

using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;

namespace Asswipe.Client.Systems.Inventory;

/// <summary>
/// Fills containers that carry a <see cref="PopulateContainerComponent"/>: each listed entity is spawned and inserted into
/// the container's grid at the first free spot, or without a grid into the first free slot that takes it. A full
/// container refuses the insertion and the entity stays spawned where the container is (with collision it falls, as any entity would). Done once per entity. A server fills its own containers.
/// </summary>
public sealed class PopulateContainerSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 41;

    [Dependency] private InventorySystem _inventory = default!;

    private readonly QueryDescription _query = new QueryDescription().WithAll<PopulateContainerComponent>().WithAny<InventoryGridComponent, ContainerComponent>();
    private readonly List<Entity> _list = new();

    /// <summary>Items that did not fit on the last fill (the entities stay spawned in the world).</summary>
    public readonly List<Entity> Refused = new();

    public override void Update(float deltaTime)
    {
        _list.Clear();
        Core.World.Query(in _query, (Entity e) => { if (!e.Get<PopulateContainerComponent>().Done && !e.Has<NetworkIdComponent>()) _list.Add(e); });
        foreach (var e in _list) Populate(e);
    }

    /// <summary>Spawns the container's items and inserts them. Returns how many went in.</summary>
    public int Populate(Entity container)
    {
        container.Get<PopulateContainerComponent>().Done = true;
        var items = container.Get<PopulateContainerComponent>().Items;
        List<GridEntry>? entries = null;
        ItemGrid? cells = null;
        if (container.Has<InventoryGridComponent>())
        {
            ref var grid = ref container.Get<InventoryGridComponent>();
            entries = grid.Entries ??= new List<GridEntry>();
            cells = grid.GridOf();
        }
        int inserted = 0;
        foreach (var id in items)
        {
            if (Proto.TryGetEntityPrototype(id) == null) { LogWarning($"Populate: '{id}' is not an entity prototype."); continue; }
            var item = Proto.SpawnFromPrototype(id);
            if (!SkeletonHierarchy.IsAlive(item)) continue;
            var size = item.Has<ItemComponent>() ? item.Get<ItemComponent>() : new ItemComponent();
            if (cells == null && ItemPlacements.FreeSlot(container, item, _inventory.WeaponOf(item), slot => SkeletonHierarchy.IsAlive(slot.Item)) is { } free)
            {
                free.Item = item;
                inserted++;
            }
            else if (cells != null && cells.TryPlace(size.CellsWide, size.CellsHigh, out int x, out int y))
            {
                entries!.Add(new GridEntry(item, x, y, size.CellsWide, size.CellsHigh));
                inserted++;
            }
            else
            {
                Refused.Add(item);
                if (container.Has<TransformComponent>() && item.Has<TransformComponent>())
                    item.Get<TransformComponent>().Position = container.Get<TransformComponent>().Position;
            }
        }
        return inserted;
    }
}

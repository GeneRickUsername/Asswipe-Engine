using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Inventory;

/// <summary>
/// Keeps items on a container nobody wears: one in a hand or on the floor. On a body <see cref="InventorySystem"/> does it.
/// WeaponPlacementSystem positions weapon items from their grip sockets.
/// </summary>
public sealed class LooseContainerSystem : EntitySystem
{
    [Dependency] private InventorySystem _inventory = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 43;

    private static readonly QueryDescription Containers = new QueryDescription().WithAll<ContainerComponent, TransformComponent>();
    private readonly List<(Entity Container, int Slot, Entity Item)> _items = new();

    /// <summary>Everything in the slots of containers nobody wears.</summary>
    public static void Collect(World world, List<(Entity Container, int Slot, Entity Item)> into)
    {
        into.Clear();
        world.Query(in Containers, (Entity e, ref ContainerComponent container) =>
        {
            if (container.Slots == null || e.Has<ArmorPieceComponent>() && SkeletonHierarchy.IsAlive(e.Get<ArmorPieceComponent>().Wearer)) return;
            for (int i = 0; i < container.Slots.Count; i++)
                if (SkeletonHierarchy.IsAlive(container.Slots[i].Item)) into.Add((e, i, container.Slots[i].Item));
        });
    }

    public override void Update(float deltaTime)
    {
        Collect(Core.World, _items);
        foreach (var (container, slot, item) in _items)
        {
            if (item.Has<WeaponModelComponent>() || !item.Has<TransformComponent>() || item.Has<ParentComponent>() || !_inventory.TryContentWorld(container, slot, out var at, out var turn)) continue;
            ref var transform = ref item.Get<TransformComponent>();
            transform.Position = at;
            transform.Rotation = turn;
            transform.WorldMatrix = transform.LocalMatrix;
        }
    }
}

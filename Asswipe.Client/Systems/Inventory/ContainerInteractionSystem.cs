using Arch.Core.Extensions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Inventory;

/// <summary>Default use of a held item on an exposed container. Grids handle their own cell placement.</summary>
public sealed class ContainerInteractionSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private InventorySystem _inventory = default!;

    [Event]
    public void OnUse(Entity<ContainerComponent> target, ref ItemInteractionEvent ev)
    {
        var container = target.Owner;
        if (ev.Handled || container != ev.Target || container.Has<InventoryGridComponent>() ||
            ev.Source is { } source && source.Owner != ev.Actor) return;
        var item = ev.Tool;
        if (item.Has<ArmorPieceComponent>() || item.Has<ContainerComponent>() || item.Has<InventoryGridComponent>()) return;
        string id = item.Has<WeaponItemComponent>() ? item.Get<WeaponItemComponent>().Weapon : "Item";
        var weapon = item.Has<WeaponItemComponent>() ? Proto.TryIndex<CombatWeaponPrototype>(id) : null;
        var slots = target.Comp.Slots;
        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (SkeletonHierarchy.IsAlive(slot.Item) || !slot.Takes(id, weapon)) continue;
            if (!_hands.LetGo(ev.Actor, item)) return;
            slot.Item = item;
            if (container.Has<ArmorPieceComponent>() && container.Get<ArmorPieceComponent>().Wearer == ev.Actor)
                _inventory.TrackSlot(ev.Actor, container, i, item, weapon);
            if (_inventory.TrySlotWorld(container, i, out var pos, out var rot))
            {
                ref var transform = ref item.Get<TransformComponent>();
                transform.Position = pos;
                transform.Rotation = rot;
            }
            ev.Handled = true;
            return;
        }
    }
}

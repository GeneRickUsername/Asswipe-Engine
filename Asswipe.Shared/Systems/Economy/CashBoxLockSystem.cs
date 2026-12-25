using Arch.Core.Extensions;
using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;

namespace Asswipe.Shared.Systems.Economy;

/// <summary>Unlocks a machine's <see cref="CashBoxComponent"/>s when their hook is pulsed, and locks them again at the next pulse.</summary>
public sealed class CashBoxLockSystem : EntitySystem
{
    private static readonly QueryDescription Boxes = new QueryDescription().WithAll<CashBoxComponent, InventoryGridComponent, MachineControlComponent>();

    [Event]
    public void OnPin(Entity<MachineComponent> machine, ref PinChangedEvent ev)
    {
        var owner = machine.Owner;
        if (!owner.Has<BoardComponent>()) return;
        var logic = owner.Get<BoardComponent>().Logic;
        Core.World.Query(in Boxes, (ref CashBoxComponent box, ref InventoryGridComponent grid, ref MachineControlComponent control) =>
        {
            if (control.Machine != owner) return;
            bool up = box.UnlockHook is { Length: > 0 } net && (logic?.Level(net) ?? 0f) >= box.Threshold;
            if (up && !box.Pulsed)
            {
                box.Unlocked = !box.Unlocked;
                if (!box.Unlocked) grid.IsOpen = false;
            }
            box.Pulsed = up;
        });
    }

    /// <summary>What is in a box goes along when its holder is screwed out of a machine or into one. It stays locked in.</summary>
    public void Carry(Entity from, Entity to)
    {
        if (!SkeletonHierarchy.IsAlive(from) || !SkeletonHierarchy.IsAlive(to) || !from.Has<InventoryGridComponent>()) return;
        var grid = from.Get<InventoryGridComponent>();
        if (grid.Entries is not { Count: > 0 }) return;
        grid.IsOpen = false;
        RemoveComponent<InventoryGridComponent>(from);
        AddComponent(to, grid);
    }
}

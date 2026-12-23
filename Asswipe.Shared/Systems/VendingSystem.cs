using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;

namespace Asswipe.Shared.Systems;

/// <summary>Drops the item of a vending machine's slot into its tray when the board fires that slot's actuator.</summary>
public sealed class VendingSystem : EntitySystem
{
    /// <summary>Gap between neighbouring items in the tray (m), and how many lie side by side.</summary>
    private const float Spacing = 0.12f;
    private const int Across = 4;

    public override void RegisterSystem() { }

    [Event]
    private void OnActuator(Entity<VendingComponent> ent, ref ActuatorFiredEvent ev)
    {
        string actuator = ev.Id;
        var slot = ent.Comp.Slots?.FirstOrDefault(s => s.Actuator == actuator);
        if (slot == null || !ent.Owner.Has<TransformComponent>()) return;
        if (slot.Stock <= 0) { LogInfo($"Machine #{ent.Owner.Id}: '{slot.Item}' is sold out."); return; }

        var item = Proto.SpawnFromPrototype(slot.Item);
        if (!Core.World.IsAlive(item) || !item.Has<TransformComponent>())
        {
            LogWarning($"Machine #{ent.Owner.Id}: '{slot.Item}' is not an item prototype.");
            return;
        }
        slot.Stock--;

        var machine = ent.Owner.Get<TransformComponent>();
        ref var vending = ref ent.Owner.Get<VendingComponent>();
        var offset = new Vector3((vending.Sold++ % Across - (Across - 1) * 0.5f) * Spacing, 0f, 0f);
        var transform = item.Get<TransformComponent>();
        transform.Position = MachineControlGeometry.ToWorld(in machine, vending.Tray + offset).ToDouble();
        transform.Rotation = machine.Rotation;
        transform.WorldMatrix = transform.LocalMatrix;
        SetComponent(item, transform);

        var vended = new ItemVendedEvent { Machine = ent.Owner, Item = item };
        RaiseLocalEvent(ref vended);
    }
}

using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;

namespace Asswipe.Shared.Systems;

/// <summary>
/// Drops the item of a vending machine's slot into its tray when the board fires that slot's actuator or puts its number
/// on the vend net, and tells the board the price and stock of the number it asks about.
/// </summary>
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
        if (slot != null) Drop(ent, slot);
    }

    /// <summary>A sale is on the wire for a single board step, so this can't wait for the frame's end.</summary>
    [Event]
    private void OnPin(Entity<VendingComponent> ent, ref PinChangedEvent ev)
    {
        if (!ent.Owner.Has<BoardComponent>() || !ent.Owner.Has<MachineHooksComponent>()) return;
        var logic = ent.Owner.Get<BoardComponent>().Logic;
        int On(string net) => (int)MathF.Round(logic?.Level(net) ?? 0f);
        VendingSlot? Numbered(int code) => code > 0 ? ent.Owner.Get<VendingComponent>().Slots?.FirstOrDefault(s => s.Code == code) : null;

        ref var vending = ref ent.Owner.Get<VendingComponent>();
        int asked = On(vending.Vend);
        bool sell = asked != vending.Asked;
        vending.Asked = asked;
        if (sell && Numbered(asked) is { } sold) Drop(ent, sold);

        vending = ref ent.Owner.Get<VendingComponent>(); // a new item can move the machine's data
        var picked = Numbered(On(vending.Pick));
        var gives = ent.Owner.Get<MachineHooksComponent>().Gives;
        (gives[vending.Price], gives[vending.Left]) = (picked?.Price ?? 0, picked?.Stock ?? 0);
    }

    private void Drop(Entity<VendingComponent> ent, VendingSlot slot)
    {
        if (!ent.Owner.Has<TransformComponent>()) return;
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
        transform.Position = MachineControlGeometry.ToWorld(in machine, vending.Tray + offset);
        transform.Rotation = machine.Rotation;
        transform.WorldMatrix = transform.LocalMatrix;
        SetComponent(item, transform);

        var vended = new ItemVendedEvent { Machine = ent.Owner, Item = item };
        RaiseLocalEvent(ref vended);
    }
}

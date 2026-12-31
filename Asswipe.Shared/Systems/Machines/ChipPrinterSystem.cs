using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>What a <see cref="ChipPrinterComponent"/> does: takes the metal when its board asks for a chip, and drops the chip in its tray when it is done.</summary>
public sealed class ChipPrinterSystem : EntitySystem
{
    [Dependency] private ChipSystem _chips = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 11; // after the boards

    private static readonly QueryDescription Printers = new QueryDescription().WithAll<ChipPrinterComponent, MachineHooksComponent, BoardComponent, TransformComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Printers, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch) Run(e, deltaTime);
    }

    /// <summary>A touch is on the wire for a single board step, and a slow frame has several, so this can't wait for the frame's end.</summary>
    [Event]
    public void OnPin(Entity<ChipPrinterComponent> machine, ref PinChangedEvent ev)
    {
        if (!machine.Owner.Has<BoardComponent>()) return;
        ref var printer = ref machine.Owner.Get<ChipPrinterComponent>();
        int asked = (int)MathF.Round(machine.Owner.Get<BoardComponent>().Logic?.Level(printer.Print) ?? 0f);
        if (asked != printer.Asked && asked != 0 && printer.Printing == 0 && _chips.Numbered(asked) is { } wanted && printer.Metal >= wanted.Metal)
        {
            printer.Metal -= wanted.Metal;
            (printer.Printing, printer.Spent) = (asked, 0f);
        }
        printer.Asked = asked;
    }

    private void Run(Entity e, float deltaTime)
    {
        ref var printer = ref e.Get<ChipPrinterComponent>();
        if (e.Get<BoardComponent>().Logic == null) printer.Asked = 0; // its board is out
        float share = 0f;
        string? done = null;
        if (printer.Printing != 0 && _chips.Numbered(printer.Printing) is { } chip)
        {
            printer.Spent += deltaTime;
            share = printer.Spent / MathF.Max(0.1f, chip.Seconds);
            if (share >= 1f) (done, printer.Printing, share) = (chip.Item, 0, 0f);
            else share = MathF.Max(1f, MathF.Floor(share * 100f)); // 0 would say that it is idle
        }
        var gives = e.Get<MachineHooksComponent>().Gives;
        (gives[printer.Stock], gives[printer.Progress]) = (printer.Metal, share);
        if (done != null) Drop(done, e.Get<TransformComponent>(), printer.Tray);
    }

    private void Drop(string prototype, TransformComponent machine, System.Numerics.Vector3 tray)
    {
        var item = Proto.SpawnFromPrototype(prototype);
        if (item == Entity.Null || !item.IsAlive() || !item.Has<TransformComponent>()) { LogWarning($"'{prototype}' is not an item."); return; }
        var t = item.Get<TransformComponent>();
        t.Position = MachineControlGeometry.ToWorld(in machine, tray);
        t.Rotation = machine.Rotation;
        t.WorldMatrix = t.LocalMatrix;
        SetComponent(item, t);
    }
}

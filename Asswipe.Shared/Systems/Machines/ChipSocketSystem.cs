using Asswipe.Shared.Prototypes.Machines;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Systems.Building;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>
/// The one chip of a device with a <see cref="ChipSocketComponent"/>: taking it out, and putting a loose one of the right size
/// in. The chip keeps its data.
/// </summary>
public sealed class ChipSocketSystem : EntitySystem
{
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private ChipSystem _chips = default!;

    private static BoardPart? In(Entity device) => device.Get<BoardComponent>().Parts?.FirstOrDefault(p => p.Id == device.Get<ChipSocketComponent>().Part);

    private static bool IsDevice(Entity device) => SkeletonHierarchy.IsAlive(device) && device.Has<ChipSocketComponent>() && device.Has<BoardComponent>();

    public static bool CanEject(Entity device) => IsDevice(device) && In(device) != null;

    /// <summary>Whether that is a loose chip that fits into this device's empty socket.</summary>
    public bool Fits(Entity item, Entity device)
    {
        if (!IsDevice(device) || In(device) != null || !SkeletonHierarchy.IsAlive(item) || !item.Has<BoardPartItemComponent>()) return false;
        var (socket, loose) = (device.Get<ChipSocketComponent>(), item.Get<BoardPartItemComponent>());
        return loose.Kind == BoardPartKind.Chip && _chips.ShapeOf(loose.Chip) is { } shape && shape.Width == socket.Width && shape.Height == socket.Height;
    }

    /// <summary>Puts a loose chip in an empty socket, wired pin by pin.</summary>
    public bool Insert(Entity actor, Entity item, Entity device)
    {
        if (!Fits(item, device)) return false;
        var socket = device.Get<ChipSocketComponent>();
        var loose = item.Get<BoardPartItemComponent>();
        var shape = _chips.ShapeOf(loose.Chip)!;
        var part = new BoardPart { Id = socket.Part, Kind = BoardPartKind.Chip, Chip = loose.Chip, Shape = shape, Mind = loose.Mind ?? Entity.Null };
        for (int i = 0; i < Math.Min(shape.Pins.Count, socket.Nets.Count); i++) part.Pins[shape.Pins[i].Id] = socket.Nets[i];
        _stock.Take(actor, item, 1);
        Rewire(device, parts => parts.Add(part));
        return true;
    }

    /// <summary>Takes the chip out, into a free hand if there is one. Returns the loose chip.</summary>
    public Entity Eject(Entity actor, Entity device)
    {
        if (!CanEject(device) || In(device) is not { Shape: { } shape } part) return Entity.Null;
        var item = Loose(part, shape);
        if (item == Entity.Null) return item;
        ref var t = ref item.Get<TransformComponent>();
        t.Position = SkeletonHierarchy.ComputeWorldMatrix(device).GetTranslation();
        t.WorldMatrix = t.LocalMatrix;
        Rewire(device, parts => parts.RemoveAll(p => p.Id == part.Id));
        var ev = new BoardItemMadeEvent(actor, item, BoardItemMadeEvent.AnyHand);
        RaiseLocalEvent(ref ev);
        return item;
    }

    /// <summary>The loose chip a chip on a board becomes, with the same mind.</summary>
    public Entity Loose(BoardPart part, ChipPrototype shape)
    {
        var item = Proto.SpawnFromPrototype(shape.Item);
        if (item == Entity.Null || !item.Has<BoardPartItemComponent>()) return Entity.Null;
        ref var data = ref item.Get<BoardPartItemComponent>();
        (data.Id, data.Kind, data.Chip, data.Mind) = (part.Id, BoardPartKind.Chip, part.Chip, part.Mind);
        return item;
    }

    private void Rewire(Entity device, Action<List<BoardPart>> change)
    {
        ref var board = ref device.Get<BoardComponent>();
        var parts = new List<BoardPart>(board.Parts ?? new());
        change(parts);
        (board.Parts, board.Logic) = (parts, null);
        DirtyReliable<BoardComponent>(device);
    }
}

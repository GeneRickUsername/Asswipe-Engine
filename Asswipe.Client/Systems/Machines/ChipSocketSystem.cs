using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Prototypes.Machines;
using Asswipe.Shared.Systems.Machines;
using Asswipe.Shared.Systems.Tools;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Alt-click on a device with a <see cref="ChipSocketComponent"/>: a screwdriver takes its chip out, and a loose chip of the
/// right size goes in. The chip keeps its data. Offline only, like boards.
/// </summary>
public sealed class ChipSocketSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private LooseBodySystem _bodies = default!;
    [Dependency] private ToolSystem _tools = default!;
    [Dependency] private ChipSystem _chips = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    /// <summary>The kind of work that opens a device (a toolStep prototype).</summary>
    private const string Open = "BoardScrew";

    [Event]
    public void OnUse(Entity<ChipSocketComponent> device, ref ItemInteractionEvent ev)
    {
        if (ev.Handled || device.Owner != ev.Target || _network.IsConnected || !device.Owner.Has<BoardComponent>()) return;
        if (ev.Tool.Has<BoardPartItemComponent>()) ev.Handled = Insert(ev.Actor, ev.Tool, device.Owner);
        else if (_tools.Fit(ev.Tool, Open).Able) ev.Handled = Eject(ev.Actor, device.Owner) != Entity.Null;
    }

    private static BoardPart? In(Entity device) => device.Get<BoardComponent>().Parts?.FirstOrDefault(p => p.Id == device.Get<ChipSocketComponent>().Part);

    /// <summary>Puts a loose chip in an empty socket, wired pin by pin.</summary>
    public bool Insert(Entity actor, Entity item, Entity device)
    {
        var socket = device.Get<ChipSocketComponent>();
        var loose = item.Get<BoardPartItemComponent>();
        if (In(device) != null || loose.Kind != BoardPartKind.Chip || _chips.ShapeOf(loose.Chip) is not { } shape) return false;
        if (shape.Width != socket.Width || shape.Height != socket.Height || !_hands.LetGo(actor, item)) return false;
        var part = new BoardPart { Id = socket.Part, Kind = BoardPartKind.Chip, Chip = loose.Chip, Shape = shape, Mind = loose.Mind ?? Entity.Null };
        for (int i = 0; i < Math.Min(shape.Pins.Count, socket.Nets.Count); i++) part.Pins[shape.Pins[i].Id] = socket.Nets[i];
        DespawnEntity(item);
        Rewire(device, parts => parts.Add(part));
        return true;
    }

    /// <summary>Takes the chip out, into a free hand if there is one. Returns the loose chip.</summary>
    public Entity Eject(Entity actor, Entity device)
    {
        if (In(device) is not { Shape: { } shape } part) return Entity.Null;
        var item = Loose(part, shape);
        if (item == Entity.Null) return item;
        ref var t = ref item.Get<TransformComponent>();
        t.Position = SkeletonHierarchy.ComputeWorldMatrix(device).GetTranslation();
        t.WorldMatrix = t.LocalMatrix;
        Rewire(device, parts => parts.RemoveAll(p => p.Id == part.Id));
        var free = HandsSystem.SelectFree(actor, item);
        if (free.Length == 0 || !_hands.Grip(actor, item, free)) _bodies.TryLoosen(item);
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

    private static void Rewire(Entity device, Action<List<BoardPart>> change)
    {
        ref var board = ref device.Get<BoardComponent>();
        var parts = new List<BoardPart>(board.Parts);
        change(parts);
        (board.Parts, board.Logic) = (parts, null);
    }
}

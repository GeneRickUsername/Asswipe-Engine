using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Building;
using Asswipe.Shared.Systems.Tools;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>
/// The rules of working on a machine's board bay (<see cref="BoardDeed"/>): what can be done with what is in hand, and doing
/// it. It runs where the machine does: on the server, or on an offline client. Reach and hands are the caller's business.
/// </summary>
public sealed class BoardWorkSystem : EntitySystem
{
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private ToolSystem _tools = default!;
    [Dependency] private ChipSystem _chips = default!;
    [Dependency] private ChipSocketSystem _sockets = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>The kinds of work a tool can do here (toolStep prototypes).</summary>
    public const string Screw = "BoardScrew", Solder = "BoardSolder", Cut = "BoardCut", Pry = "BoardPry";
    /// <summary>What comes off a bay.</summary>
    private const string Cover = "BayCover", Board = "CircuitBoard";
    /// <summary>How long (s) a pulser holds a net.</summary>
    private const float PulseSeconds = 0.3f;
    /// <summary>The share of prying's time that has to have passed here: messages don't arrive evenly.</summary>
    private const double PryShare = 0.8;

    private readonly Dictionary<Entity, (Entity Machine, double Since)> _prying = new();
    private double _time;

    public override void Update(float deltaTime) => _time += deltaTime;

    /// <summary>A board by itself. A device in hand has one too, but inside.</summary>
    public static bool LooseBoard(Entity item) => item.Has<BoardComponent>() && !item.Has<MachineComponent>();

    public bool Can(Entity item, string step) => item != Entity.Null && _tools.Fit(item, step).Able;

    private static bool Is(Entity item, BoardTool tool) => item != Entity.Null && item.Has<BoardToolComponent>() && item.Get<BoardToolComponent>().Tool == tool;

    /// <summary>A machine's board as it lies there now.</summary>
    public readonly record struct Layout(List<BoardPart> Parts, List<BoardWire> Wires, List<BoardPin> Pins)
    {
        public BoardPin? Find(string point)
        {
            foreach (var pin in Pins) if (BoardEditing.Point(in pin) == point) return pin;
            return null;
        }
    }

    public Layout LayoutOf(Entity machine)
    {
        var board = machine.Get<BoardComponent>();
        var parts = BoardEditing.Laid(board.Parts);
        var (sources, sinks) = BoardTerminals.Of(Core.World, machine);
        var wires = BoardEditing.Wires(parts, board.Wires, sources, sinks);
        return new Layout(parts, wires, BoardEditing.Pins(parts, wires, sources, sinks));
    }

    /// <summary>What keeps this from being done with that in hand, or null when nothing does. Changes nothing.</summary>
    public string? Problem(Entity item, Entity machine, in BoardDeed deed)
    {
        if (deed.Act == BoardAct.InsertChip) return _sockets.Fits(item, machine) ? null : "it doesn't fit";
        if (deed.Act == BoardAct.EjectChip) return !Can(item, Screw) ? "that takes a screwdriver" : ChipSocketSystem.CanEject(machine) ? null : "no chip in it";
        if (!SkeletonHierarchy.IsAlive(machine) || !machine.Has<BoardBayComponent>() || !machine.Has<BoardComponent>() || !machine.Has<TransformComponent>()) return "no board there";

        var bay = machine.Get<BoardBayComponent>();
        bool empty = item == Entity.Null, open = BoardBays.Unlocked(in bay);
        switch (deed.Act)
        {
            case BoardAct.ScrewOut or BoardAct.ScrewIn:
                if (bay.CoverOff) return "the cover is off";
                if (!Can(item, Screw)) return "that takes a screwdriver";
                if (deed.X < 0 || deed.X >= BoardBays.Screws.Length) return "no screw there";
                return (bay.ScrewsOut >> deed.X & 1) == (deed.Act == BoardAct.ScrewOut ? 0 : 1) ? null : "it already is";
            case BoardAct.TakeCover:
                return bay.CoverOff ? "the cover is off" : !BoardBays.Unscrewed(in bay) ? "it is screwed on" : empty ? null : "that takes an empty hand";
        }

        if (!bay.CoverOff) return "the cover is on";
        switch (deed.Act)
        {
            case BoardAct.PutCover:
                return empty || !item.Has<BayCoverComponent>() ? "that is no cover" : open ? "shut the mount first" : null;
            case BoardAct.OpenMount or BoardAct.ShutMount:
                return empty ? null : "that takes an empty hand";
            case BoardAct.PutBoard:
                return empty || !LooseBoard(item) ? "that is no board" : !bay.BoardOut ? "there is a board in it already" : open ? null : "open the mount first";
        }

        if (bay.BoardOut) return "no board";
        switch (deed.Act)
        {
            case BoardAct.StartPry or BoardAct.PryOut:
                return !Can(item, Pry) ? "that takes a crowbar" : open ? null : "the mount holds the board: open it first";
            case BoardAct.TakePart:
                return !empty ? "that takes an empty hand" : open ? "shut the mount first" : PartOf(LayoutOf(machine), deed.A) != null ? null : "it is gone";
            case BoardAct.PlacePart:
                if (empty || !item.Has<BoardPartItemComponent>()) return "that is no part";
                var parts = LayoutOf(machine).Parts;
                return BoardEditing.Place(ref parts, Loose(item, deed.Turn), deed.X, deed.Y) ? null : "put it in an empty slot";
        }

        var layout = LayoutOf(machine);
        if (deed.Act == BoardAct.CutWire) return !Can(item, Cut) ? "that doesn't cut" : WireOf(layout, deed) != null ? null : "it is gone";
        if (layout.Find(deed.A ?? "") is not { } pin) return "that pin is gone";
        switch (deed.Act)
        {
            case BoardAct.Join:
                if (!Is(item, pin.Mechanical ? BoardTool.Axle : BoardTool.Wire)) return pin.Mechanical ? "it takes an axle, not a wire" : "it takes a wire, not an axle";
                if (layout.Find(deed.B ?? "") is not { } other) return "that pin is gone";
                var wires = layout.Wires;
                return pin.Mechanical != other.Mechanical ? "an axle and a wire don't join" : BoardEditing.Lay(ref wires, pin, other) ? null : pin.Mechanical ? "already joined" : "already wired";
            case BoardAct.Solder:
                return !Can(item, Solder) ? "that doesn't solder" : BoardEditing.LooseEnds(layout.Wires, pin) > 0 ? null
                    : BoardEditing.NeedsSolder(in pin) ? "no loose wire here" : pin.Mechanical ? "axles need no solder" : "hooks need no solder";
            case BoardAct.CutPin:
                return !Can(item, Cut) ? "that doesn't cut" : WiresOn(layout, deed.A!) ? null : "nothing to cut";
            case BoardAct.Pulse:
                return !Is(item, BoardTool.Pulser) ? "that is no pulser" : NetOf(layout, pin).Length > 0 ? null : "nothing to pulse";
            default:
                return "that can't be done";
        }
    }

    private static BoardPart? PartOf(in Layout layout, string id) => layout.Parts.FirstOrDefault(p => p.Id == id && p.X >= 0 && p.Y >= 0);

    private static BoardWire? WireOf(in Layout layout, BoardDeed deed) => layout.Wires.FirstOrDefault(w => w.A == deed.A && w.B == deed.B);

    private static bool WiresOn(in Layout layout, string point) => layout.Wires.Any(w => w.A == point || w.B == point);

    /// <summary>What a pulser drives. A hook goes by its own name; a part's pin by its node's.</summary>
    private static string NetOf(in Layout layout, in BoardPin pin) => pin.Kind is BoardPinKind.Source or BoardPinKind.Sink
        ? pin.Net : BoardEditing.Nets(layout.Wires)(BoardEditing.Point(in pin));

    /// <summary>The part a loose one becomes on a board.</summary>
    private BoardPart Loose(Entity item, int turn)
    {
        var data = item.Get<BoardPartItemComponent>();
        return new BoardPart
        {
            Id = data.Id ?? "", Kind = data.Kind, Value = data.Value, Min = data.Min, Max = data.Max,
            Threshold = data.Threshold, High = data.High, Chip = data.Chip ?? "", Shape = _chips.ShapeOf(data.Chip ?? ""), Mind = data.Mind ?? Entity.Null,
            Turn = data.Kind == BoardPartKind.Chip ? turn & 3 : 0
        };
    }

    /// <summary>Does it, or says why not.</summary>
    public string? Do(Entity actor, Entity item, Entity machine, in BoardDeed deed)
    {
        if (Problem(item, machine, deed) is { } problem) return problem;
        if (deed.Act == BoardAct.InsertChip) return _sockets.Insert(actor, item, machine) ? null : "it doesn't fit";
        if (deed.Act == BoardAct.EjectChip) return _sockets.Eject(actor, machine) != Entity.Null ? null : "it is stuck";
        if (deed.Act >= BoardAct.PlacePart) return Wire(actor, item, machine, deed);

        var bay = machine.Get<BoardBayComponent>();
        switch (deed.Act)
        {
            case BoardAct.ScrewOut or BoardAct.ScrewIn:
                bay.ScrewsOut ^= 1 << deed.X;
                // With the last screw gone it falls off.
                bay.CoverOff = BoardBays.Unscrewed(in bay) && Release(Cover, actor, machine, BoardItemMadeEvent.NoHand) != Entity.Null;
                break;
            case BoardAct.TakeCover:
                bay.CoverOff = Release(Cover, actor, machine, deed.Hand) != Entity.Null;
                break;
            case BoardAct.PutCover:
                _stock.Take(actor, item, 1);
                bay.CoverOff = false; // its screws are still out
                break;
            case BoardAct.OpenMount or BoardAct.ShutMount:
                bay.MountOpen = deed.Act == BoardAct.OpenMount;
                bay.Mount = bay.MountOpen ? 1f : 0f;
                break;
            case BoardAct.StartPry:
                foreach (var gone in _prying.Keys.Where(e => !SkeletonHierarchy.IsAlive(e)).ToList()) _prying.Remove(gone);
                _prying[actor] = (machine, _time);
                return null;
            case BoardAct.PryOut:
                if (!_prying.TryGetValue(actor, out var work) || work.Machine != machine || _time - work.Since < (_tools.Seconds(item, Pry) ?? 0f) * PryShare) return "it is still stuck";
                _prying.Remove(actor);
                var board = machine.Get<BoardComponent>();
                if (Release(Board, actor, machine, deed.Hand, loose => loose.Get<BoardComponent>() = new BoardComponent { Parts = board.Parts, Wires = board.Wires }) == Entity.Null) return "it is stuck";
                machine.Get<BoardComponent>() = new BoardComponent { Parts = new() };
                DirtyReliable<BoardComponent>(machine);
                bay.BoardOut = true;
                bay.Pry = 0f;
                break;
            case BoardAct.PutBoard:
                var put = item.Get<BoardComponent>();
                _stock.Take(actor, item, 1);
                machine.Get<BoardComponent>() = new BoardComponent { Parts = put.Parts, Wires = put.Wires };
                DirtyReliable<BoardComponent>(machine);
                bay.BoardOut = false;
                break;
        }
        machine.Get<BoardBayComponent>() = bay;
        DirtyReliable<BoardBayComponent>(machine);
        return null;
    }

    /// <summary>Parts and wires, on a board that is in its bay.</summary>
    private string? Wire(Entity actor, Entity item, Entity machine, BoardDeed deed)
    {
        var layout = LayoutOf(machine);
        var (parts, wires) = (layout.Parts, layout.Wires);
        switch (deed.Act)
        {
            case BoardAct.PlacePart:
                BoardEditing.Place(ref parts, Loose(item, deed.Turn), deed.X, deed.Y);
                _stock.Take(actor, item, 1);
                break;
            case BoardAct.TakePart:
                var part = PartOf(layout, deed.A)!;
                var frame = BoardBays.FrameOf(in machine.Get<TransformComponent>(), in machine.Get<BoardBayComponent>());
                var taken = ItemOf(part);
                if (taken == Entity.Null) return $"no item for a {part.Kind}";
                BoardEditing.Take(ref parts, ref wires, part.Id);
                HandOver(actor, taken, frame, BoardEditing.Center(part), machine.Get<BoardBayComponent>().Eject, deed.Hand);
                break;
            case BoardAct.Join:
                BoardEditing.Lay(ref wires, layout.Find(deed.A)!.Value, layout.Find(deed.B)!.Value);
                break;
            case BoardAct.Solder:
                BoardEditing.Solder(ref wires, layout.Find(deed.A)!.Value);
                break;
            case BoardAct.CutPin:
                BoardEditing.CutPin(ref wires, layout.Find(deed.A)!.Value);
                break;
            case BoardAct.CutWire:
                BoardEditing.CutWire(ref wires, WireOf(layout, deed)!);
                break;
            case BoardAct.Pulse:
                var probes = machine.Get<BoardComponent>().Probes ?? new Dictionary<string, float>();
                probes[NetOf(layout, layout.Find(deed.A)!.Value)] = PulseSeconds;
                machine.Get<BoardComponent>().Probes = probes;
                return null;
        }
        Rewire(machine, parts, wires);
        return null;
    }

    private void Rewire(Entity machine, List<BoardPart> parts, List<BoardWire> wires)
    {
        ref var board = ref machine.Get<BoardComponent>();
        board.Parts = BoardEditing.Compile(parts, wires).Parts; // the net names follow the wires
        board.Wires = wires;
        board.Logic = null; // rebuilt on the next tick; latches start over
        DirtyReliable<BoardComponent>(machine);
    }

    /// <summary>The loose item a part becomes.</summary>
    private Entity ItemOf(BoardPart part)
    {
        if (part.Shape is { } shape) return _sockets.Loose(part, shape);
        var item = Proto.SpawnFromPrototype($"Board{part.Kind}");
        if (item != Entity.Null)
            item.Get<BoardPartItemComponent>() = new BoardPartItemComponent
            {
                Id = part.Id, Kind = part.Kind, Value = part.Value, Min = part.Min, Max = part.Max, Threshold = part.Threshold, High = part.High
            };
        return item;
    }

    /// <summary>Shakes the board in a machine's bay: parts fall out in front of it, and soldered wire ends come loose.</summary>
    /// <param name="falls">Asked for each part, whether it falls out.</param>
    /// <param name="loosens">Asked for each soldered wire end, whether it comes loose.</param>
    public void Shake(Entity machine, Func<bool> falls, Func<bool> loosens)
    {
        var bay = machine.Get<BoardBayComponent>();
        if (bay.BoardOut) return;
        var layout = LayoutOf(machine);
        var (parts, wires) = (layout.Parts, layout.Wires);
        var solder = layout.Pins.Where(p => BoardEditing.NeedsSolder(in p)).Select(p => BoardEditing.Point(in p)).ToHashSet();
        var frame = BoardBays.FrameOf(in machine.Get<TransformComponent>(), in bay);
        bool changed = false;
        foreach (var part in layout.Parts)
        {
            if (part.X < 0 || part.Y < 0 || !falls()) continue;
            var item = ItemOf(part);
            if (item == Entity.Null) continue;
            BoardEditing.Take(ref parts, ref wires, part.Id);
            HandOver(Entity.Null, item, frame, BoardEditing.Center(part), bay.Eject, BoardItemMadeEvent.NoHand);
            changed = true;
        }
        wires = wires.Select(w =>
        {
            bool a = !w.LooseA && solder.Contains(w.A) && loosens(), b = !w.LooseB && solder.Contains(w.B) && loosens();
            changed |= a || b;
            return a || b ? new BoardWire { A = w.A, B = w.B, LooseA = w.LooseA || a, LooseB = w.LooseB || b } : w;
        }).ToList();
        if (changed) Rewire(machine, parts, wires);
    }

    /// <summary>Makes the item that comes off a bay.</summary>
    private Entity Release(string prototype, Entity actor, Entity machine, int hand, Action<Entity>? with = null)
    {
        var item = Proto.SpawnFromPrototype(prototype);
        if (item == Entity.Null) return item;
        with?.Invoke(item);
        var bay = machine.Get<BoardBayComponent>();
        HandOver(actor, item, BoardBays.FrameOf(in machine.Get<TransformComponent>(), in bay), Vector2.Zero, bay.Eject, hand);
        return item;
    }

    private void HandOver(Entity actor, Entity item, in BoardFrame frame, Vector2 at, float lift, int hand)
    {
        var t = item.Get<TransformComponent>();
        t.Position = frame.World(at, lift);
        t.Rotation = frame.Rotation;
        t.WorldMatrix = t.LocalMatrix;
        SetComponent(item, t);
        var ev = new BoardItemMadeEvent(actor, item, hand);
        RaiseLocalEvent(ref ev);
    }
}

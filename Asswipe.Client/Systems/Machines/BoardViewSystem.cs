using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Systems.IK;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Draws every <see cref="BoardBayComponent"/> (cover and screws, or the hooks, mount and board behind them) and the parts
/// and wires of boards that are out of one, from stand-in boxes.
/// </summary>
public sealed class BoardViewSystem : EntitySystem
{
    [Dependency] private BoardToolSystem _tools = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 45; // after the hands have solved, for a held board

    private static readonly QueryDescription Bays = new QueryDescription().WithAll<BoardBayComponent, TransformComponent>();
    private static readonly QueryDescription LooseBoards = new QueryDescription().WithAll<BoardComponent, ItemComponent, TransformComponent>()
        .WithNone<StoredMeshComponent, CarriedUnseenComponent, MachineComponent>();

    /// <summary>What a piece moves with: the bay, or the mount and the board in it.</summary>
    private enum Rides : byte { Bay, Board }

    private readonly record struct Piece(Entity Entity, Vector2 At, float Lift, float Turn, Rides On);

    /// <summary>What a drawing depends on, besides where it is. Edits replace a board's lists, so those compare by reference.</summary>
    private readonly record struct Look(bool Bay, bool Open, int Screws, bool Board, List<BoardPart>? Parts, List<BoardWire>? Wires,
        string Hooks, BoardPin? Selected);

    private readonly record struct Place(BoardFrame Bay, BoardFrame Board);

    private sealed class Drawing
    {
        public Look Look;
        public Place? At;
        public readonly List<Piece> Pieces = new();
    }

    private readonly Dictionary<Entity, Drawing> _drawings = new();
    private readonly List<Entity> _bays = new(), _loose = new(), _gone = new();

    public override void Update(float deltaTime)
    {
        _bays.Clear();
        _loose.Clear();
        Core.World.Query(in Bays, (Entity e) => _bays.Add(e));
        Core.World.Query(in LooseBoards, (Entity e) => _loose.Add(e));

        foreach (var machine in _bays)
        {
            var bay = machine.Get<BoardBayComponent>();
            bool board = bay.CoverOff && !bay.BoardOut && machine.Has<BoardComponent>();
            var (sources, sinks) = bay.CoverOff ? BoardTerminals.Of(Core.World, machine) : (new List<string>(), new List<string>());
            var look = new Look(true, bay.CoverOff, bay.ScrewsOut, board, board ? machine.Get<BoardComponent>().Parts : null,
                board ? machine.Get<BoardComponent>().Wires : null, $"{string.Join(",", sources)}|{string.Join(",", sinks)}",
                _tools.Selected is { } s && s.Machine == machine ? s.Pin : null);
            var frame = BoardBays.FrameOf(in machine.Get<TransformComponent>(), in bay);
            var place = new Place(frame, BoardBays.MountFrame(in frame, in bay));
            Show(machine, look, place, sources, sinks);
        }

        foreach (var item in _loose)
        {
            var board = item.Get<BoardComponent>();
            var frame = BoardFrame.From(SkeletonHierarchy.ComputeWorldMatrix(item).GetTranslation(), FABRIKSolverSystem.ComputeWorldRotation(item));
            Show(item, new Look(false, false, 0, true, board.Parts, board.Wires, "", null), new Place(frame, frame), new(), new());
        }

        _gone.Clear();
        foreach (var owner in _drawings.Keys)
            if (!_bays.Contains(owner) && !_loose.Contains(owner)) _gone.Add(owner);
        foreach (var owner in _gone)
        {
            Erase(_drawings[owner]);
            _drawings.Remove(owner);
        }
    }

    private void Erase(Drawing drawing)
    {
        foreach (var piece in drawing.Pieces)
            if (piece.Entity.IsAlive()) DespawnEntity(piece.Entity);
        drawing.Pieces.Clear();
        drawing.At = null;
    }

    private void Show(Entity owner, Look look, Place place, List<string> sources, List<string> sinks)
    {
        if (!_drawings.TryGetValue(owner, out var drawing)) _drawings[owner] = drawing = new Drawing();
        if (drawing.Pieces.Count == 0 || drawing.Look != look)
        {
            Erase(drawing);
            drawing.Look = look;
            if (look.Bay) DrawBay(drawing, look);
            if (look.Board || look.Open) DrawBoard(drawing, look, sources, sinks);
        }
        if (drawing.At == place) return;
        drawing.At = place;
        var (bayTurn, boardTurn) = (place.Bay.Rotation, place.Board.Rotation);
        foreach (var piece in drawing.Pieces)
        {
            if (!piece.Entity.IsAlive()) continue;
            ref var t = ref piece.Entity.Get<TransformComponent>();
            bool rides = piece.On == Rides.Board;
            t.Position = (rides ? place.Board : place.Bay).World(piece.At, piece.Lift);
            t.Rotation = (rides ? boardTurn : bayTurn) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, piece.Turn);
            t.WorldMatrix = t.LocalMatrix;
        }
    }

    private void Box(Drawing drawing, string prototype, Rides on, Vector2 at, float lift, Vector3 size, float turn = 0f)
    {
        var e = Proto.SpawnFromPrototype(prototype);
        if (e == Entity.Null) return;
        e.Get<TransformComponent>().Scale = size;
        drawing.Pieces.Add(new Piece(e, at, lift, turn, on));
    }

    /// <summary>A model at its own size; a wire or an axle, which is 1 m long, is stretched to its length.</summary>
    private void Model(Drawing drawing, string prototype, Rides on, Vector2 at, float lift, float turn = 0f, float length = 1f) =>
        Box(drawing, prototype, on, at, lift, new Vector3(length, 1f, 1f), turn);

    private void DrawBay(Drawing drawing, Look look)
    {
        var half = BoardBays.HalfSize;
        const float rim = 0.012f, depth = BoardBays.CoverLift;
        Box(drawing, "BayHousing", Rides.Bay, Vector2.Zero, 0.003f, new Vector3(half.X * 2f, half.Y * 2f, 0.006f));
        foreach (int side in new[] { -1, 1 })
        {
            Box(drawing, "BayHousing", Rides.Bay, new Vector2(side * half.X, 0f), depth / 2f, new Vector3(rim, half.Y * 2f + rim, depth));
            Box(drawing, "BayHousing", Rides.Bay, new Vector2(0f, side * half.Y), depth / 2f, new Vector3(half.X * 2f, rim, depth));
        }
        if (!look.Open)
        {
            Model(drawing, "BayCoverPlate", Rides.Bay, Vector2.Zero, depth);
            for (int i = 0; i < BoardBays.Screws.Length; i++)
                if ((look.Screws >> i & 1) == 0)
                    Model(drawing, "BayScrew", Rides.Bay, BoardBays.Screws[i], depth + 0.006f, MathF.PI / 4f);
            return;
        }
        // The mount: a bar over the board's top edge, with a grip in the middle.
        Box(drawing, "BayMount", Rides.Board, new Vector2(0f, BoardBays.MountTop), 0.02f, new Vector3(BoardBays.BoardSize.X, 0.012f, 0.04f));
        Box(drawing, "BayMount", Rides.Board, new Vector2(0f, BoardBays.MountTop + 0.004f), 0.04f, new Vector3(0.16f, 0.022f, 0.026f));
    }

    /// <summary>How high over the board (m) the middle of the axles and what they turn is.</summary>
    private const float AxleLift = 0.0255f;

    private void DrawBoard(Drawing drawing, Look look, List<string> sources, List<string> sinks)
    {
        // A loose board's own model is its plate.
        if (look.Bay && look.Board)
            Model(drawing, "BoardPlate", Rides.Board, Vector2.Zero, 0f);

        var parts = BoardEditing.Laid(look.Parts);
        var wires = look.Board ? BoardEditing.Wires(parts, look.Wires, sources, sinks) : new List<BoardWire>();
        foreach (var part in parts)
        {
            if (part.X < 0 || part.Y < 0) continue;
            if (part.Shape is { } chip)
            {
                // Its pins stick out from under it, and a light dot marks the notch.
                var body = ChipLayout.Size(chip.Width, chip.Height, part.Turn) - new Vector2(ChipLayout.Square);
                var notch = ChipLayout.Turned(new Vector2(-(chip.Width - 2.2f), chip.Height - 2.2f) * ChipLayout.Square / 2f, part.Turn);
                Box(drawing, "BoardBlockChip", Rides.Board, BoardEditing.Center(part), 0.011f, new Vector3(body.X, body.Y, 0.016f));
                Model(drawing, "BoardChipNotch", Rides.Board, BoardEditing.Center(part) + notch, 0.02f);
                continue;
            }
            if (part.Kind is BoardPartKind.Motor or BoardPartKind.Dynamo or BoardPartKind.PositionSensor or BoardPartKind.Gear or BoardPartKind.Clutch or BoardPartKind.Spring)
            {
                Model(drawing, $"BoardBlock{part.Kind}", Rides.Board, BoardEditing.CellCenter(part.X, part.Y), AxleLift);
                continue;
            }
            string block = part.Kind switch
            {
                BoardPartKind.Actuator => "BoardBlockActuator",
                BoardPartKind.Latch or BoardPartKind.Pulse => "BoardBlockMemory",
                BoardPartKind.Not or BoardPartKind.And or BoardPartKind.Or or BoardPartKind.Comparator => "BoardBlockGate",
                _ => "BoardBlockLevel"
            };
            Model(drawing, block, Rides.Board, BoardEditing.CellCenter(part.X, part.Y), 0.01f);
        }

        var pins = BoardEditing.Pins(parts, wires, sources, sinks);
        foreach (var pin in pins)
        {
            bool picked = look.Selected == pin;
            if (pin.Mechanical)
            {
                if (picked) Box(drawing, "BoardPinPicked", Rides.Board, pin.At, AxleLift, new Vector3(0.014f, 0.016f, 0.016f));
                else Model(drawing, "BoardPinAxle", Rides.Board, pin.At, AxleLift);
                continue;
            }
            if (!BoardEditing.NeedsSolder(in pin))
            {
                // A hook: a stem out of the bay's back, turned up at the end.
                string hook = picked ? "BoardPinPicked" : "BoardHook";
                Box(drawing, hook, Rides.Bay, pin.At, 0.025f, new Vector3(0.008f, 0.008f, 0.05f));
                Box(drawing, hook, Rides.Bay, pin.At + new Vector2(0f, 0.008f), 0.05f, new Vector3(0.008f, 0.024f, 0.008f));
                continue;
            }
            string pad = pin.Kind == BoardPinKind.Out ? "BoardPinOut" : pin.Net.Length > 0 && pin.Kind == BoardPinKind.Power ? "BoardPinPower" : "BoardPinIn";
            if (picked) Box(drawing, "BoardPinPicked", Rides.Board, pin.At, 0.018f, new Vector3(0.014f, 0.014f, 0.012f));
            else Model(drawing, pad, Rides.Board, pin.At, 0.018f);
        }

        // Wires to hooks that aren't here (a loose board's) hang unseen.
        var places = pins.ToDictionary(p => BoardEditing.Point(in p), p => p.At);
        var turning = pins.Where(p => p.Mechanical).Select(p => BoardEditing.Point(in p)).ToHashSet();
        foreach (var wire in wires)
        {
            if (!places.TryGetValue(wire.A, out var from) || !places.TryGetValue(wire.B, out var to)) continue;
            var line = to - from;
            if (turning.Contains(wire.A))
            {
                Model(drawing, "BoardAxle", Rides.Board, (from + to) / 2f, AxleLift, MathF.Atan2(line.Y, line.X), line.Length());
                continue;
            }
            Model(drawing, BoardEditing.Carries(wire) ? "BoardWire" : "BoardWireLoose", Rides.Board, (from + to) / 2f, 0.022f, MathF.Atan2(line.Y, line.X), line.Length());
        }
    }
}

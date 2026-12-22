using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Work on a machine's logic board with what is in your hands, the same for a character and the admin ghost. Holding a
/// board tool or part near a machine shows its board over the panel; Alt-click then places the held part, solders two
/// pins, cuts or pulses one, and an empty hand lifts a part off. Offline only.
/// </summary>
public sealed class BoardToolSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 6; // after the admin ghost has placed its hands

    private const float ShowRange = 3f;
    private const float Lift = 0.16f;

    private static readonly QueryDescription Machines = new QueryDescription().WithAll<MachineComponent, BoardComponent, TransformComponent>();
    private static readonly QueryDescription Players = new QueryDescription().WithAll<HandsComponent, CombatMovementComponent>();
    private static readonly QueryDescription Outputs = new QueryDescription().WithAll<MachineControlComponent, DoodadOutputComponent>();
    private static readonly QueryDescription Readers = new QueryDescription().WithAll<MachineControlComponent, MachineSlotComponent>();
    private static readonly QueryDescription Indicators = new QueryDescription().WithAll<MachineIndicatorComponent>();

    private readonly List<Entity> _visuals = new();
    private Entity _shown = Entity.Null;
    private string _drawn = "";
    private Entity _hint = Entity.Null;
    private BoardPin? _selected;
    private Entity _selectedOn = Entity.Null;

    private readonly record struct Frame(Vector3D<double> Center, Vector3 Right, Vector3 Up, Vector3 Normal)
    {
        public Vector3D<double> World(Vector2 at, float lift = 0f) => Center + (Right * at.X + Up * at.Y + Normal * lift).ToDouble();
    }

    private static Frame FrameOf(Entity machine)
    {
        var t = machine.Get<TransformComponent>();
        var m = machine.Get<MachineComponent>();
        var normal = Vector3.Normalize(Vector3.Transform(m.PanelNormal, t.Rotation));
        var right = Vector3.Cross(Vector3.UnitY, normal);
        right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.Transform(Vector3.UnitX, t.Rotation);
        var center = MachineInteraction.PickPoint(in t, in m) + (normal * Lift).ToDouble();
        return new Frame(center, right, Vector3.Cross(normal, right), normal);
    }

    /// <summary>The ghost if there is one, else the local character.</summary>
    private Entity Actor()
    {
        var found = AdminGhostSystem.Find(Core.World);
        if (found != Entity.Null) return found;
        Core.World.Query(in Players, (Entity e, ref CombatMovementComponent m) =>
        {
            if (found == Entity.Null && m.PlayerControlled) found = e;
        });
        return found;
    }

    private static bool Workable(Entity item) => item != Entity.Null && (item.Has<BoardToolComponent>() || item.Has<BoardPartItemComponent>());

    private bool Working(Entity actor) => actor != Entity.Null && actor.Has<HandsComponent>() &&
        HandsSystem.All(actor).Any(hand => Workable(HandsSystem.Held(hand)));

    /// <summary>Where the cursor's line meets a shown board, on the board's plane.</summary>
    private bool UnderCursor(Entity actor, Vector3D<double> origin, Vector3 dir, out Entity machine, out Vector2 at)
    {
        machine = _shown;
        at = default;
        if (!Working(actor) || machine == Entity.Null || !machine.IsAlive()) return false;
        var frame = FrameOf(machine);
        float facing = Vector3.Dot(dir, frame.Normal);
        if (facing > -1e-3f) return false;
        float distance = Vector3.Dot((frame.Center - origin).ToFloat(), frame.Normal) / facing;
        if (distance <= 0f) return false;
        var hit = (origin - frame.Center).ToFloat() + dir * distance;
        at = new Vector2(Vector3.Dot(hit, frame.Right), Vector3.Dot(hit, frame.Up));
        return MathF.Abs(at.X) <= BoardEditing.TerminalU + 0.03f && MathF.Abs(at.Y) <= 0.25f;
    }

    private (List<string> Sources, List<string> Sinks) Terminals(Entity machine)
    {
        var sources = new SortedSet<string>(StringComparer.Ordinal);
        var sinks = new SortedSet<string>(StringComparer.Ordinal);
        Core.World.Query(in Outputs, (ref MachineControlComponent c, ref DoodadOutputComponent o) =>
        {
            if (c.Machine == machine && !string.IsNullOrEmpty(o.Pin)) sources.Add(o.Pin);
        });
        Core.World.Query(in Readers, (ref MachineControlComponent c, ref MachineSlotComponent s) =>
        {
            if (c.Machine == machine && !string.IsNullOrEmpty(s.Pin)) sources.Add(s.Pin);
        });
        Core.World.Query(in Indicators, (ref MachineIndicatorComponent i) =>
        {
            if (i.Machine == machine && !string.IsNullOrEmpty(i.Net)) sinks.Add(i.Net);
        });
        return (sources.ToList(), sinks.ToList());
    }

    private static string Describe(List<BoardWire> wires, in BoardPin pin)
    {
        var nodes = new WireNodes(wires.Select(w => (w.A, w.B)));
        string point = BoardEditing.Point(in pin);
        int others = wires.SelectMany(w => new[] { w.A, w.B }).Distinct().Count(p => p != point && nodes.Joined(p, point));
        string wire = others > 0 ? $"joined to {others} other pin{(others == 1 ? "" : "s")}" : "not wired";
        return pin.Kind switch
        {
            BoardPinKind.Source => $"terminal '{pin.Net}' (from a control), {wire}",
            BoardPinKind.Sink => $"terminal '{pin.Net}' (to a lamp or gauge), {wire}",
            BoardPinKind.In => $"{pin.Part} input {pin.Index + 1}, {wire}",
            BoardPinKind.Power => $"{pin.Part} power, {wire}",
            _ => $"{pin.Part} output, {wire}"
        };
    }

    /// <summary>
    /// Alt-click (or hover, with <paramref name="click"/> false) on a shown board. False when the cursor is not on one,
    /// so the click goes to whatever else is there.
    /// </summary>
    public bool Use(Entity actor, Vector3D<double> origin, Vector3 dir, bool click, out string message)
    {
        message = "";
        if (_network.IsConnected || !UnderCursor(actor, origin, dir, out var machine, out var at)) return false;
        var item = HandsSystem.Held(HandsSystem.Active(actor));
        var parts = BoardEditing.Laid(machine.Get<BoardComponent>().Parts);
        var (sources, sinks) = Terminals(machine);
        var wires = BoardEditing.Wires(parts, machine.Get<BoardComponent>().Wires, sources, sinks);
        var pins = BoardEditing.Pins(parts, wires, sources, sinks);
        var pin = BoardEditing.PinAt(pins, at);
        var run = pin == null ? BoardEditing.WireAt(pins, wires, at) : null;
        var cell = BoardEditing.CellAt(at);
        var part = cell is { } c ? BoardEditing.PartAt(parts, c.X, c.Y) : null;

        message = pin is { } p ? Describe(wires, in p)
            : run != null ? "wire"
            : part != null ? $"{part.Id} ({part.Kind})"
            : cell != null ? "empty slot" : "board";
        if (!click) return true;

        if (HandReachSystem.AttachedDistance(actor, FrameOf(machine).World(at)) > HandReachSystem.Config(actor).Reach)
        {
            message += ": too far";
            return true;
        }
        if (HandReachSystem.Busy(actor) || !ActRules.CanAct(actor)) return true;

        if (item != Entity.Null && item.Has<BoardPartItemComponent>())
        {
            var data = item.Get<BoardPartItemComponent>();
            var added = new BoardPart
            {
                Id = data.Id ?? "", Kind = data.Kind, Value = data.Value, Min = data.Min, Max = data.Max,
                Threshold = data.Threshold, High = data.High
            };
            if (cell is not { } free || !BoardEditing.Place(ref parts, added, free.X, free.Y) || !_hands.LetGo(actor, item))
            {
                message += ": put it in an empty slot";
                return true;
            }
            DespawnEntity(item);
            Commit(machine, parts, wires);
        }
        else if (item != Entity.Null && item.Has<BoardToolComponent>())
        {
            var tool = item.Get<BoardToolComponent>().Tool;
            if (tool == BoardTool.Cutter && pin == null && run != null)
            {
                BoardEditing.CutWire(ref wires, run);
                Commit(machine, parts, wires);
                return true;
            }
            if (pin is not { } target) return true;
            switch (tool)
            {
                case BoardTool.Solder:
                    if (_selected is not { } first || _selectedOn != machine)
                    {
                        (_selected, _selectedOn) = (target, machine);
                        message += ": now click the other end";
                        return true;
                    }
                    _selected = null;
                    if (BoardEditing.Solder(ref wires, first, target)) Commit(machine, parts, wires);
                    else message += ": already wired";
                    break;
                case BoardTool.Cutter:
                    if (BoardEditing.CutPin(ref wires, target)) Commit(machine, parts, wires);
                    else message += ": nothing to cut";
                    break;
                case BoardTool.Pulser:
                    // A terminal is driven by its own name; a part's pin by its node's.
                    var net = target.Kind is BoardPinKind.Source or BoardPinKind.Sink
                        ? target.Net
                        : BoardEditing.Nets(wires)(BoardEditing.Point(in target));
                    if (net.Length == 0) message += ": nothing to pulse";
                    else
                    {
                        var probes = machine.Get<BoardComponent>().Probes ?? new Dictionary<string, float>();
                        probes[net] = 0.3f;
                        machine.Get<BoardComponent>().Probes = probes;
                    }
                    break;
            }
        }
        else if (item == Entity.Null && part != null)
        {
            var taken = SpawnPart(part, FrameOf(machine).World(at, 0.02f));
            if (taken == Entity.Null) { message = $"No item for a {part.Kind}."; return true; }
            var grips = HandsSystem.SelectFree(actor, taken);
            if (grips.Length == 0 || !_hands.Grip(actor, taken, grips)) { DespawnEntity(taken); return true; }
            BoardEditing.Take(ref parts, ref wires, part.Id);
            _selected = null;
            Commit(machine, parts, wires);
        }
        return true;
    }

    private static void Commit(Entity machine, List<BoardPart> parts, List<BoardWire> wires)
    {
        ref var board = ref machine.Get<BoardComponent>();
        board.Parts = BoardEditing.Compile(parts, wires).Parts; // the net names follow the wires
        board.Wires = wires;
        board.Logic = null; // rebuilt on the next tick; latches start over
    }

    private Entity SpawnPart(BoardPart part, Vector3D<double> at)
    {
        var item = Proto.SpawnFromPrototype($"Board{part.Kind}");
        if (item == Entity.Null) return item;
        ref var data = ref item.Get<BoardPartItemComponent>();
        data = new BoardPartItemComponent
        {
            Id = part.Id, Kind = part.Kind, Value = part.Value, Min = part.Min, Max = part.Max,
            Threshold = part.Threshold, High = part.High
        };
        var t = item.Get<TransformComponent>();
        t.Position = at;
        t.WorldMatrix = t.LocalMatrix;
        SetComponent(item, t);
        return item;
    }

    public override void Update(float deltaTime)
    {
        var actor = Actor();
        var nearest = Entity.Null;
        if (!_network.IsConnected && Working(actor) && actor.Has<TransformComponent>())
        {
            var from = actor.Get<TransformComponent>().Position;
            double best = ShowRange;
            Core.World.Query(in Machines, (Entity e, ref TransformComponent t) =>
            {
                var d = t.Position - from;
                double flat = Math.Sqrt(d.X * d.X + d.Z * d.Z);
                if (flat < best) (nearest, best) = (e, flat);
            });
        }

        if (nearest == Entity.Null)
        {
            Clear();
            _selected = null;
            return;
        }

        var parts = BoardEditing.Laid(nearest.Get<BoardComponent>().Parts);
        var (sources, sinks) = Terminals(nearest);
        if (_selectedOn != nearest) _selected = null;
        var wires = BoardEditing.Wires(parts, nearest.Get<BoardComponent>().Wires, sources, sinks);
        string signature = $"{BoardYaml.Write(parts, wires)}|{string.Join(",", sources)}|{string.Join(",", sinks)}|{_selected}";
        if (nearest != _shown || signature != _drawn) Draw(nearest, parts, wires, sources, sinks, signature);

        if (_hint.IsAlive() && EditorViewport.TryMouseRay(out var origin, out var dir))
        {
            string text = Use(actor, origin, dir, false, out var message) ? message : "Board: hold Alt and click";
            _hint.Get<WidgetTextComponent>().Text = text;
        }
    }

    private void Clear()
    {
        foreach (var e in _visuals)
            if (e.IsAlive()) DespawnEntity(e);
        _visuals.Clear();
        _shown = Entity.Null;
        _drawn = "";
        if (_hint.IsAlive()) Proto.DespawnWidget(_hint);
        _hint = Entity.Null;
    }

    private void Draw(Entity machine, List<BoardPart> parts, List<BoardWire> wires, List<string> sources, List<string> sinks, string signature)
    {
        Clear();
        _shown = machine;
        _drawn = signature;
        _hint = Proto.SpawnWidget("BoardHint", layer: 6);
        var frame = FrameOf(machine);
        var facing = Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            frame.Right.X, frame.Right.Y, frame.Right.Z, 0,
            frame.Up.X, frame.Up.Y, frame.Up.Z, 0,
            frame.Normal.X, frame.Normal.Y, frame.Normal.Z, 0,
            0, 0, 0, 1));

        void Box(string prototype, Vector2 at, float lift, Vector3 size, float turn = 0f)
        {
            var e = Proto.SpawnFromPrototype(prototype);
            if (e == Entity.Null) return;
            var t = e.Get<TransformComponent>();
            t.Position = frame.World(at, lift);
            t.Rotation = facing * Quaternion.CreateFromAxisAngle(frame.Normal, turn);
            t.Scale = size;
            t.WorldMatrix = t.LocalMatrix;
            SetComponent(e, t);
            _visuals.Add(e);
        }

        Box("BoardPlate", Vector2.Zero, -0.012f, new Vector3(BoardEditing.TerminalU * 2f + 0.06f, 0.48f, 0.006f));
        foreach (var part in parts)
        {
            if (part.X < 0 || part.Y < 0) continue;
            string block = part.Kind switch
            {
                BoardPartKind.Actuator => "BoardBlockActuator",
                BoardPartKind.Latch or BoardPartKind.Pulse => "BoardBlockMemory",
                BoardPartKind.Not or BoardPartKind.And or BoardPartKind.Or or BoardPartKind.Comparator => "BoardBlockGate",
                _ => "BoardBlockLevel"
            };
            var size = BoardEditing.PartSize;
            Box(block, BoardEditing.CellCenter(part.X, part.Y), 0f, new Vector3(size.X, size.Y, 0.014f));
        }

        var pins = BoardEditing.Pins(parts, wires, sources, sinks);
        foreach (var pin in pins)
        {
            string look = _selected is { } s && s.Kind == pin.Kind && s.Part == pin.Part && s.Index == pin.Index && s.Net == pin.Net
                ? "BoardPinPicked"
                : pin.Kind is BoardPinKind.Out or BoardPinKind.Source ? "BoardPinOut" : "BoardPinIn";
            Box(look, pin.At, 0.008f, new Vector3(0.014f, 0.014f, 0.012f));
        }

        var places = pins.ToDictionary(p => BoardEditing.Point(in p), p => p.At);
        foreach (var wire in wires)
        {
            if (!places.TryGetValue(wire.A, out var from) || !places.TryGetValue(wire.B, out var to)) continue;
            var line = to - from;
            Box("BoardWire", (from + to) / 2f, 0.012f, new Vector3(line.Length(), 0.004f, 0.004f), MathF.Atan2(line.Y, line.X));
        }
    }
}

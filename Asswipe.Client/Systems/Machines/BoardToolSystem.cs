using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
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
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Machines;
using Asswipe.Shared.Systems.Tools;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Work on a machine's board bay with what is in your hands, by Alt-click, the same for a character and the admin ghost.
/// Any tool will do that is good enough for the step (Assets/Prototypes/Tools/Tools.yml).
/// A screwdriver takes the cover's screws out; behind it parts are placed and lifted, and wires laid, soldered, cut and
/// pulsed. An empty hand tilts the mount open by its bar, which frees the board; a crowbar then pries it out, into the
/// hand that holds it or onto the floor. A board goes back in the open mount and is swung shut by hand.
/// Offline only. <see cref="BoardViewSystem"/> draws it all.
/// </summary>
public sealed class BoardToolSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private LooseBodySystem _bodies = default!;
    [Dependency] private ToolSystem _tools = default!;
    [Dependency] private ChipSocketSystem _sockets = default!;
    [Dependency] private ChipSystem _chips = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 6; // after the admin ghost has placed its hands

    private const float ShowRange = 3f;
    /// <summary>How fast (1/s) a mount let go halfway finishes its travel.</summary>
    private const float MountSpeed = 6f;
    /// <summary>The kinds of work a tool can do here (toolStep prototypes).</summary>
    private const string Screw = "BoardScrew", Solder = "BoardSolder", Cut = "BoardCut", Pry = "BoardPry";

    private static readonly QueryDescription Bays = new QueryDescription().WithAll<BoardBayComponent, BoardComponent, TransformComponent>();
    private static readonly QueryDescription Grips = new QueryDescription().WithAll<BayGripComponent>();
    private static readonly QueryDescription Players = new QueryDescription().WithAll<HandsComponent, CombatMovementComponent>();
    private readonly List<Entity> _scratch = new();
    private Entity _hint = Entity.Null;
    /// <summary>How the chip in hand will lie on the board: quarter turns clockwise.</summary>
    public int Turn { get; private set; }

    /// <summary>The pin a wire or an axle is being run from.</summary>
    public (Entity Machine, BoardPin Pin)? Selected { get; private set; }

    private enum Job : byte { Bar, Board, Pry }

    /// <summary>
    /// What the held attack button is doing: swinging the mount by its bar or by the board in it (from a height on the
    /// bay, known a moment after the click, and from how far open), or prying.
    /// </summary>
    private readonly record struct Work(Entity Machine, Job Job, float Start = 0f, float? From = null, bool Held = false, bool Moved = false);
    private Work? _work;

    private static BoardFrame FrameOf(Entity machine) =>
        BoardBays.FrameOf(in machine.Get<TransformComponent>(), in machine.Get<BoardBayComponent>());

    /// <summary>The plane being worked on: the cover, or the mount behind it however far it is open.</summary>
    private static BoardFrame WorkFrame(Entity machine)
    {
        var bay = machine.Get<BoardBayComponent>();
        var frame = FrameOf(machine);
        return bay.CoverOff ? BoardBays.MountFrame(in frame, in bay) : frame;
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

    private static bool Is(Entity item, BoardTool tool) => item != Entity.Null && item.Has<BoardToolComponent>() && item.Get<BoardToolComponent>().Tool == tool;

    private bool Can(Entity item, string step) => item != Entity.Null && _tools.Fit(item, step).Able;

    private bool Workable(Entity item) => item != Entity.Null && (item.Has<BoardToolComponent>() || Can(item, Screw) || Can(item, Solder) || Can(item, Cut) || Can(item, Pry) || item.Has<BoardPartItemComponent>() ||
        item.Has<BayCoverComponent>() || LooseBoard(item));

    /// <summary>A board by itself. A device in hand has one too, but inside.</summary>
    private static bool LooseBoard(Entity item) => item.Has<BoardComponent>() && !item.Has<MachineComponent>();

    private bool Working(Entity actor) => actor != Entity.Null && actor.Has<HandsComponent>() &&
        HandsSystem.All(actor).Any(hand => Workable(HandsSystem.Held(hand)));

    /// <summary>Where a line meets a bay's plane, and how far along.</summary>
    private static bool Meets(in BoardFrame frame, Vector3D<double> origin, Vector3 dir, out Vector2 at, out float distance)
    {
        at = default;
        distance = 0f;
        float facing = Vector3.Dot(dir, frame.Normal);
        if (facing > -1e-3f) return false;
        distance = Vector3.Dot((frame.Center - origin).ToFloat(), frame.Normal) / facing;
        if (distance <= 0f) return false;
        var hit = (origin - frame.Center).ToFloat() + dir * distance;
        at = new Vector2(Vector3.Dot(hit, frame.Right), Vector3.Dot(hit, frame.Up));
        return true;
    }

    /// <summary>The nearest bay the cursor's line goes into.</summary>
    private bool UnderCursor(Vector3D<double> origin, Vector3 dir, out Entity machine, out Vector2 at)
    {
        var found = Entity.Null;
        Vector2 where = default;
        float best = float.MaxValue;
        Core.World.Query(in Bays, (Entity e) =>
        {
            if (!Meets(WorkFrame(e), origin, dir, out var hit, out float distance) || distance >= best || !BoardBays.Contains(hit)) return;
            (found, where, best) = (e, hit, distance);
        });
        (machine, at) = (found, where);
        return found != Entity.Null;
    }

    private static bool InReach(Entity actor, Entity machine, Vector2 at) =>
        HandReachSystem.AttachedDistance(actor, FrameOf(machine).World(at)) <= HandReachSystem.Config(actor).Reach;

    /// <summary>Whether the actor can do something there now; says so when it is too far.</summary>
    private static bool Able(Entity actor, Entity machine, Vector2 at, ref string message)
    {
        if (!InReach(actor, machine, at)) { message += ": too far"; return false; }
        return !HandReachSystem.Busy(actor) && ActRules.CanAct(actor);
    }

    private static string Describe(List<BoardWire> wires, in BoardPin pin)
    {
        var nodes = new WireNodes(wires.Where(BoardEditing.Carries).Select(w => (w.A, w.B)));
        string point = BoardEditing.Point(in pin);
        int others = wires.SelectMany(w => new[] { w.A, w.B }).Distinct().Count(p => p != point && nodes.Joined(p, point));
        string wire = others > 0 ? $"joined to {others} other pin{(others == 1 ? "" : "s")}" : pin.Mechanical ? "no axle on it" : "not wired";
        int loose = BoardEditing.LooseEnds(wires, pin);
        if (loose > 0) wire += $", {loose} loose wire end{(loose == 1 ? "" : "s")} to solder";
        if (pin.Part.Length > 0 && pin.Net.Length > 0)
            return $"{pin.Part} pin {pin.Index + 1}, {pin.Net} ({pin.Kind switch { BoardPinKind.Power => "power", BoardPinKind.Out => "out", _ => "in" }}), {wire}";
        return pin.Kind switch
        {
            BoardPinKind.Source => $"hook '{pin.Net}' (from a control), {wire}",
            BoardPinKind.Sink => $"hook '{pin.Net}' (to a lamp or gauge), {wire}",
            BoardPinKind.In => $"{pin.Part} input {pin.Index + 1}, {wire}",
            BoardPinKind.Power => $"{pin.Part} power, {wire}",
            _ => $"{pin.Part} output, {wire}"
        };
    }

    /// <summary>
    /// Alt-click (or hover, with <paramref name="click"/> false) on a board bay. False when there is nothing to do there
    /// with what is in hand, so the click goes to whatever else is there.
    /// </summary>
    public bool Use(Entity actor, Vector3D<double> origin, Vector3 dir, bool click, out string message)
    {
        message = "";
        if (_network.IsConnected || !UnderCursor(origin, dir, out var machine, out var at)) return false;
        var item = HandsSystem.Held(HandsSystem.Active(actor));
        if (item != Entity.Null && !Workable(item)) return false;
        return machine.Get<BoardBayComponent>().CoverOff
            ? UseOpen(actor, item, machine, at, click, ref message)
            : UseCover(actor, item, machine, at, click, ref message);
    }

    private bool UseCover(Entity actor, Entity item, Entity machine, Vector2 at, bool click, ref string message)
    {
        ref var bay = ref machine.Get<BoardBayComponent>();
        bool unscrewed = BoardBays.Unscrewed(in bay);
        if (Can(item, Screw))
        {
            int screw = BoardBays.ScrewAt(at);
            message = screw < 0 ? "panel cover: click its screws" : (bay.ScrewsOut >> screw & 1) == 0 ? "screw: take out" : "screw: put in";
            if (screw < 0 || !click || !Able(actor, machine, at, ref message)) return true;
            bay.ScrewsOut ^= 1 << screw;
            if (BoardBays.Unscrewed(in bay)) TakeCover(actor, machine, Entity.Null);
            return true;
        }
        if (item == Entity.Null && unscrewed)
        {
            message = "panel cover: take off";
            if (click && Able(actor, machine, at, ref message)) TakeCover(actor, machine, HandsSystem.Active(actor));
            return true;
        }
        if (item == Entity.Null) return false; // the machine behind it
        message = "panel cover: it is screwed on";
        return true;
    }

    private void TakeCover(Entity actor, Entity machine, Entity hand)
    {
        var cover = Release("BayCover", actor, machine, hand);
        if (cover != Entity.Null) machine.Get<BoardBayComponent>().CoverOff = true;
    }

    private bool UseOpen(Entity actor, Entity item, Entity machine, Vector2 at, bool click, ref string message)
    {
        var bay = machine.Get<BoardBayComponent>();
        if (item != Entity.Null && item.Has<BayCoverComponent>())
        {
            bool shut = !BoardBays.Unlocked(in bay);
            message = shut ? "put the cover on" : "shut the mount first";
            if (!click || !shut || !Able(actor, machine, at, ref message) || !_hands.LetGo(actor, item)) return true;
            DespawnEntity(item);
            machine.Get<BoardBayComponent>().CoverOff = false; // its screws are still out
            return true;
        }
        if (item != Entity.Null && LooseBoard(item))
        {
            message = !bay.BoardOut ? "there is a board in it already"
                : !BoardBays.Unlocked(in bay) ? "open the mount first" : "put the board in the mount";
            if (!click || !bay.BoardOut || !BoardBays.Unlocked(in bay) || !Able(actor, machine, at, ref message)) return true;
            var board = item.Get<BoardComponent>();
            if (!_hands.LetGo(actor, item)) return true;
            DespawnEntity(item);
            machine.Get<BoardComponent>() = new BoardComponent { Parts = board.Parts, Wires = board.Wires };
            machine.Get<BoardBayComponent>().BoardOut = false;
            return true;
        }
        if (Can(item, Pry) && (BoardBays.Unlocked(in bay) || !Can(item, Cut) && !Can(item, Solder)))
        {
            bool ready = !bay.BoardOut && BoardBays.Unlocked(in bay);
            message = ready ? "pry the board out: hold the button" : bay.BoardOut ? "no board" : "the mount holds the board: open it first";
            if (ready && click && Able(actor, machine, at, ref message)) _work = new Work(machine, Job.Pry);
            return true;
        }
        if (Can(item, Screw)) { message = "the cover is off"; return true; }

        if (item == Entity.Null && BoardBays.OnBar(at))
        {
            message = BoardBays.Unlocked(in bay) ? "mount: drag up to shut it" : "mount: drag down to open it";
            if (!click || !Able(actor, machine, at, ref message)) return true;
            _work = new Work(machine, Job.Bar, bay.Mount);
            var grip = GripOn(actor, machine);
            grip.MountHand = HandsSystem.Active(actor);
            grip.MountAt = at.X;
            if (grip.BoardHand == grip.MountHand) grip.BoardHand = Entity.Null;
            AddComponent(actor, grip);
            return true;
        }
        if (bay.BoardOut) { message = "no board"; return true; }
        if (item == Entity.Null && BoardBays.Unlocked(in bay))
        {
            var hand = HandsSystem.Active(actor);
            var grip = GripOn(actor, machine);
            bool holding = grip.BoardHand == hand;
            message = holding ? "board: drag up to shut it in, or click to let go" : "board: click to hold it, or drag up to shut it in";
            if (!click || !Able(actor, machine, at, ref message)) return true;
            _work = new Work(machine, Job.Board, bay.Mount, Held: holding);
            grip.BoardHand = hand;
            grip.BoardAt = at;
            AddComponent(actor, grip);
            return true;
        }
        UseBoard(actor, item, machine, at, click, ref message);
        return true;
    }

    private static BayGripComponent GripOn(Entity actor, Entity machine)
    {
        var grip = actor.Has<BayGripComponent>() ? actor.Get<BayGripComponent>() : new BayGripComponent();
        return grip.Machine == machine ? grip : new BayGripComponent { Machine = machine };
    }

    /// <summary>
    /// Makes the item that comes off a bay: into <paramref name="hand"/> if that can take it, else falling in front of it.
    /// </summary>
    private Entity Release(string prototype, Entity actor, Entity machine, Entity hand)
    {
        var item = Proto.SpawnFromPrototype(prototype);
        if (item == Entity.Null) return item;
        var frame = FrameOf(machine);
        var t = item.Get<TransformComponent>();
        t.Position = frame.World(Vector2.Zero, machine.Get<BoardBayComponent>().Eject);
        t.Rotation = frame.Rotation;
        t.WorldMatrix = t.LocalMatrix;
        SetComponent(item, t);
        if (HandsSystem.Valid(hand) && _hands.Grip(actor, item, new[] { hand })) item.Get<TransformComponent>().Rotation = Quaternion.Identity;
        else _bodies.TryLoosen(item);
        return item;
    }

    private void TakeBoard(Entity actor, Entity machine)
    {
        var hand = actor.Has<BayGripComponent>() && actor.Get<BayGripComponent>().Machine == machine ? actor.Get<BayGripComponent>().BoardHand : Entity.Null;
        var item = Release("CircuitBoard", actor, machine, hand);
        if (item == Entity.Null) return;
        var board = machine.Get<BoardComponent>();
        item.Get<BoardComponent>() = new BoardComponent { Parts = board.Parts, Wires = board.Wires };
        machine.Get<BoardComponent>() = new BoardComponent { Parts = new() };
        ref var bay = ref machine.Get<BoardBayComponent>();
        bay.BoardOut = true;
        bay.Pry = 0f;
        Selected = null;
    }

    /// <summary>Parts and wires, on a board that is in its bay.</summary>
    private void UseBoard(Entity actor, Entity item, Entity machine, Vector2 at, bool click, ref string message)
    {
        var parts = BoardEditing.Laid(machine.Get<BoardComponent>().Parts);
        var (sources, sinks) = BoardTerminals.Of(Core.World, machine);
        var wires = BoardEditing.Wires(parts, machine.Get<BoardComponent>().Wires, sources, sinks);
        var pins = BoardEditing.Pins(parts, wires, sources, sinks);
        var pin = BoardEditing.PinAt(pins, at);
        var run = pin == null ? BoardEditing.WireAt(pins, wires, at) : null;
        var cell = BoardEditing.CellAt(at);
        var part = cell is { } c ? BoardEditing.PartAt(parts, c.X, c.Y) : null;

        message = pin is { } p ? Describe(wires, in p)
            : run != null ? pins.Any(q => q.Mechanical && BoardEditing.Point(in q) == run.A) ? "axle" : BoardEditing.Carries(run) ? "wire" : "wire, not soldered"
            : part != null ? part.Shape is { } chip ? $"{chip.Name} ({chip.Width} x {chip.Height} chip)" : $"{part.Id} ({part.Kind})"
            : cell != null ? "empty slot" : "board";
        if (item != Entity.Null && item.Has<BoardPartItemComponent>() && item.Get<BoardPartItemComponent>().Kind == BoardPartKind.Chip)
            message += $", {InputActions.Short(GameAction.TurnPart)} turns the chip ({Turn * 90} degrees)";
        if (!click || !Able(actor, machine, at, ref message)) return;

        if (item != Entity.Null && item.Has<BoardPartItemComponent>())
        {
            var data = item.Get<BoardPartItemComponent>();
            var added = new BoardPart
            {
                Id = data.Id ?? "", Kind = data.Kind, Value = data.Value, Min = data.Min, Max = data.Max,
                Threshold = data.Threshold, High = data.High, Chip = data.Chip ?? "", Shape = _chips.ShapeOf(data.Chip ?? ""), Mind = data.Mind ?? Entity.Null,
                Turn = data.Kind == BoardPartKind.Chip ? Turn : 0
            };
            if (added.Kind == BoardPartKind.Chip && added.Shape is { } fits && ChipLayout.Cells(fits.Width, fits.Height, Turn) is var (across, down) && (across > 1 || down > 1))
                message += $", needs {across} x {down} slots from here to the right and down";
            if (cell is not { } free || !BoardEditing.Place(ref parts, added, free.X, free.Y) || !_hands.LetGo(actor, item))
            {
                message += ": put it in an empty slot";
                return;
            }
            DespawnEntity(item);
            Commit(machine, parts, wires);
        }
        else if (item != Entity.Null)
        {
            if (pin == null && run != null && Can(item, Cut))
            {
                BoardEditing.CutWire(ref wires, run);
                Commit(machine, parts, wires);
                return;
            }
            if (pin is not { } target) return;
            if (!item.Has<BoardToolComponent>())
            {
                // One that can do both solders where there is something to solder.
                if (Can(item, Solder) && BoardEditing.Solder(ref wires, target)) Commit(machine, parts, wires);
                else if (Can(item, Cut) && BoardEditing.CutPin(ref wires, target)) Commit(machine, parts, wires);
                else if (Can(item, Cut)) message += ": nothing to cut";
                else if (Can(item, Solder)) message += BoardEditing.NeedsSolder(in target) ? ": no loose wire here" : target.Mechanical ? ": axles need no solder" : ": hooks need no solder";
                return;
            }
            switch (item.Get<BoardToolComponent>().Tool)
            {
                case BoardTool.Wire or BoardTool.Axle:
                    bool axle = item.Get<BoardToolComponent>().Tool == BoardTool.Axle;
                    if (axle != target.Mechanical)
                    {
                        message += target.Mechanical ? ": it takes an axle, not a wire" : ": it takes a wire, not an axle";
                        return;
                    }
                    if (Selected is not { } first || first.Machine != machine || first.Pin.Mechanical != axle)
                    {
                        Selected = (machine, target);
                        message += ": now click the other end";
                        return;
                    }
                    Selected = null;
                    if (BoardEditing.Lay(ref wires, first.Pin, target)) Commit(machine, parts, wires);
                    else message += axle ? ": already joined" : ": already wired";
                    break;
                case BoardTool.Pulser:
                    // A hook is driven by its own name; a part's pin by its node's.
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
            if (taken == Entity.Null) { message = $"No item for a {part.Kind}."; return; }
            var grips = HandsSystem.SelectFree(actor, taken);
            if (grips.Length == 0 || !_hands.Grip(actor, taken, grips)) { DespawnEntity(taken); return; }
            BoardEditing.Take(ref parts, ref wires, part.Id);
            Selected = null;
            Commit(machine, parts, wires);
        }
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
        var item = part.Shape is { } shape ? _sockets.Loose(part, shape) : Proto.SpawnFromPrototype($"Board{part.Kind}");
        if (item == Entity.Null) return item;
        if (part.Shape == null) item.Get<BoardPartItemComponent>() = new BoardPartItemComponent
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
        if (InputActions.IsDown(GameAction.Interact) && InputActions.IsPressed(GameAction.TurnPart)) Turn = (Turn + 1) % 4;
        bool ray = EditorViewport.TryMouseRay(out var origin, out var dir);
        if (_work is { } work && !Continue(work, actor, ray, origin, dir, deltaTime))
        {
            _work = null;
            // A click on a board already held, without moving it, lets go of it.
            if (work is { Job: Job.Board, Held: true, Moved: false } && actor.IsAlive() && actor.Has<BayGripComponent>())
                actor.Get<BayGripComponent>().BoardHand = Entity.Null;
        }
        Settle(deltaTime);
        CheckGrips(actor);
        if (Selected is { } from && (!from.Machine.IsAlive() || !Is(HandsSystem.Held(HandsSystem.Active(actor)), from.Pin.Mechanical ? BoardTool.Axle : BoardTool.Wire))) Selected = null;
        ShowHint(actor, ray, origin, dir);
    }

    /// <summary>One frame of swinging a mount or prying. False when it stops.</summary>
    private bool Continue(Work work, Entity actor, bool ray, Vector3D<double> origin, Vector3 dir, float deltaTime)
    {
        if (!ray || actor == Entity.Null || !work.Machine.IsAlive() || !work.Machine.Has<BoardBayComponent>() || !ActRules.CanAct(actor) ||
            !InputActions.IsDown(GameAction.Interact) || !InputActions.IsDown(GameAction.Attack) ||
            !Meets(FrameOf(work.Machine), origin, dir, out var at, out _) || !InReach(actor, work.Machine, Vector2.Zero))
            return false;
        ref var bay = ref work.Machine.Get<BoardBayComponent>();
        var held = HandsSystem.Held(HandsSystem.Active(actor));
        if (work.Job != Job.Pry)
        {
            // The hand that took it, still empty: switching hands lets go.
            if (held != Entity.Null || !actor.Has<BayGripComponent>()) return false;
            var grip = actor.Get<BayGripComponent>();
            if ((work.Job == Job.Bar ? grip.MountHand : grip.BoardHand) != HandsSystem.Active(actor)) return false;
            float from = work.From ?? at.Y;
            bay.Mount = BoardBays.Dragged(work.Start, from, at.Y);
            _work = work with { From = from, Moved = work.Moved || MathF.Abs(at.Y - from) > 0.01f };
            return true;
        }
        if (held == Entity.Null || _tools.Seconds(held, Pry) is not { } seconds || bay.BoardOut || !BoardBays.Unlocked(in bay) ||
            !Meets(WorkFrame(work.Machine), origin, dir, out var on, out _) || !BoardBays.Contains(on)) return false;
        bay.Pry = MathF.Min(1f, bay.Pry + deltaTime / MathF.Max(0.1f, seconds));
        if (bay.Pry < 1f) return true;
        TakeBoard(actor, work.Machine);
        return false;
    }

    /// <summary>A mount let go halfway goes to the nearer end, and a board let go halfway sinks back.</summary>
    private void Settle(float deltaTime)
    {
        Core.World.Query(in Bays, (Entity e, ref BoardBayComponent bay) =>
        {
            bool worked = _work is { } work && work.Machine == e;
            if (!worked || _work!.Value.Job == Job.Pry)
                bay.Mount = BoardBays.Unlocked(in bay) ? MathF.Min(1f, bay.Mount + MountSpeed * deltaTime) : MathF.Max(0f, bay.Mount - MountSpeed * deltaTime);
            if (!worked || _work!.Value.Job != Job.Pry) bay.Pry = MathF.Max(0f, bay.Pry - 2f * deltaTime);
        });
    }

    /// <summary>Hands come off a bay when they are needed elsewhere, can't reach it, or there is nothing left to hold.</summary>
    private void CheckGrips(Entity actor)
    {
        _scratch.Clear();
        Core.World.Query(in Grips, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            var grip = e.Get<BayGripComponent>();
            bool Free(Entity hand) => HandsSystem.Valid(hand) && HandsSystem.All(e).Contains(hand) && HandsSystem.Held(hand) == Entity.Null;
            bool near = e == actor && grip.Machine.IsAlive() && grip.Machine.Has<BoardBayComponent>() && !HandReachSystem.Busy(e) &&
                ActRules.CanAct(e) && !e.Has<MachineOperatorComponent>() && InReach(e, grip.Machine, Vector2.Zero);
            if (!near || _work is not { Job: Job.Bar } || !Free(grip.MountHand)) grip.MountHand = Entity.Null;
            if (!near || !Free(grip.BoardHand)) grip.BoardHand = Entity.Null;
            else
            {
                var bay = grip.Machine.Get<BoardBayComponent>();
                if (!bay.CoverOff || bay.BoardOut || !BoardBays.Unlocked(in bay) && _work is not { Job: Job.Board }) grip.BoardHand = Entity.Null;
            }
            if (grip.MountHand == Entity.Null && grip.BoardHand == Entity.Null) RemoveComponent<BayGripComponent>(e);
            else e.Get<BayGripComponent>() = grip;
        }
    }

    /// <summary>Says what the cursor is on while the actor is by an open bay, or by any bay with something to use on it.</summary>
    private void ShowHint(Entity actor, bool ray, Vector3D<double> origin, Vector3 dir)
    {
        bool show = false;
        if (!_network.IsConnected && actor != Entity.Null && actor.Has<TransformComponent>())
        {
            bool working = Working(actor);
            var from = actor.Get<TransformComponent>().Position;
            Core.World.Query(in Bays, (Entity e, ref BoardBayComponent bay, ref TransformComponent t) =>
            {
                var d = t.Position - from;
                show |= (working || bay.CoverOff) && Math.Sqrt(d.X * d.X + d.Z * d.Z) < ShowRange;
            });
        }
        if (!show)
        {
            if (_hint.IsAlive()) Proto.DespawnWidget(_hint);
            _hint = Entity.Null;
            return;
        }
        if (!_hint.IsAlive()) _hint = Proto.SpawnWidget("BoardHint", layer: 6);
        if (_hint.IsAlive())
            _hint.Get<WidgetTextComponent>().Text = ray && Use(actor, origin, dir, false, out var message) ? message : "Board: hold Alt and click";
    }
}

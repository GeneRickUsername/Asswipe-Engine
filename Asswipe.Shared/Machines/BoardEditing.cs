using System.Numerics;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Machines;

namespace Asswipe.Shared.Machines;

/// <summary>A point wires join: a part's input, power or output pin, or a terminal at the board's edge.</summary>
public enum BoardPinKind : byte { In, Power, Out, Source, Sink }

/// <summary>
/// One pin. <see cref="Part"/> is the part's id (empty for a terminal); <see cref="Index"/> the input number, or a chip's pin number (for And and
/// Or, one past the last is "add an input"); <see cref="Net"/> the terminal's net, or the name of a chip's pin. <see cref="At"/> is on the board's
/// plane: metres right and up of its middle. A <see cref="Mechanical"/> one takes axles, any other takes wires.
/// </summary>
public readonly record struct BoardPin(BoardPinKind Kind, string Part, int Index, string Net, Vector2 At, bool Mechanical = false);

/// <summary>
/// Changes to a logic board made with hands and tools. Every change returns a new list and leaves the old one alone.
/// Wires join any two pins once their ends on the board are soldered, and everything joined is one node (<see cref="WireNodes"/>). Terminals are the machine's doodads: sources (controls, readers) on the left, sinks (lamps, gauges) on the right.
/// </summary>
public static class BoardEditing
{
    public const int Columns = 6, Rows = 4;
    public static readonly Vector2 CellSize = new(0.13f, 0.11f);
    public static readonly Vector2 PartSize = new(0.076f, 0.06f);
    public const float TerminalU = 0.45f;
    /// <summary>How near (m) a click must be to a pin.</summary>
    public const float PinRadius = 0.016f;

    public static Vector2 CellCenter(int x, int y) =>
        new((x - (Columns - 1) / 2f) * CellSize.X, ((Rows - 1) / 2f - y) * CellSize.Y);

    public static (int X, int Y)? CellAt(Vector2 at)
    {
        int x = (int)MathF.Floor(at.X / CellSize.X + Columns / 2f);
        int y = (int)MathF.Floor(Rows / 2f - at.Y / CellSize.Y);
        return x is >= 0 and < Columns && y is >= 0 and < Rows ? (x, y) : null;
    }

    /// <summary>How near (m) a click must be to a wire.</summary>
    public const float WireRadius = 0.008f;

    private static bool Takes(BoardPartKind kind) => kind != BoardPartKind.Source;
    /// <summary>Whether a part's input, and its output, turns an axle. A motor takes a wire and turns one; a dynamo and a sensor the other way round.</summary>
    private static (bool In, bool Out) Mechanical(BoardPartKind kind) => kind switch
    {
        BoardPartKind.Motor => (false, true),
        BoardPartKind.Dynamo or BoardPartKind.PositionSensor => (true, false),
        BoardPartKind.Gear or BoardPartKind.Clutch or BoardPartKind.Spring => (true, true),
        _ => (false, false)
    };

    /// <summary>Whether a part has a power pin. Mechanical ones need none, and a dynamo makes its own.</summary>
    private static bool Powered(BoardPartKind kind) => kind is not (BoardPartKind.Dynamo or BoardPartKind.Gear or BoardPartKind.Clutch or BoardPartKind.Spring);

    private static bool Many(BoardPartKind kind) => kind is BoardPartKind.And or BoardPartKind.Or;

    /// <summary>How many cells a part takes, across and down. Its own place is the top left one.</summary>
    public static (int Across, int Down) Cells(BoardPart part) => part.Shape is { } shape ? ChipLayout.Cells(shape.Width, shape.Height, part.Turn) : (1, 1);

    /// <summary>The middle of a part on the board.</summary>
    public static Vector2 Center(BoardPart part)
    {
        var (across, down) = Cells(part);
        return (CellCenter(part.X, part.Y) + CellCenter(part.X + across - 1, part.Y + down - 1)) / 2f;
    }

    private static bool Free(IEnumerable<BoardPart> parts, BoardPart part, int x, int y)
    {
        var (across, down) = Cells(part);
        if (x < 0 || y < 0 || x + across > Columns || y + down > Rows) return false;
        for (int i = 0; i < across * down; i++)
            if (PartAt(parts, x + i % across, y + i / across) is { } other && other != part) return false;
        return true;
    }

    /// <summary>Copies the parts, giving each one without a place the first free cell.</summary>
    public static List<BoardPart> Laid(IEnumerable<BoardPart>? parts)
    {
        var list = parts?.Select(p => p.Copy()).ToList() ?? new();
        foreach (var part in list.Where(p => p.X < 0 || p.Y < 0))
            for (int next = 0; next < Columns * Rows; next++) // one that fits nowhere stays off the board
            {
                if (!Free(list, part, next % Columns, next / Columns)) continue;
                (part.X, part.Y) = (next % Columns, next / Columns);
                break;
            }
        return list;
    }

    public static BoardPart? PartAt(IEnumerable<BoardPart> parts, int x, int y) => 
        parts.FirstOrDefault(p => p.X >= 0 && p.Y >= 0 && x >= p.X && y >= p.Y && x < p.X + Cells(p).Across && y < p.Y + Cells(p).Down);

    /// <summary>The name a pin goes by in <see cref="BoardWire"/>.</summary>
    public static string Point(in BoardPin pin) => pin.Kind switch
    {
        BoardPinKind.Source => "src:" + pin.Net,
        BoardPinKind.Sink => "sink:" + pin.Net,
        _ when pin.Net.Length > 0 => ChipPoint(pin.Part, pin.Net),
        BoardPinKind.In => $"part:{pin.Part}:in:{pin.Index}",
        BoardPinKind.Power => $"part:{pin.Part}:pw",
        _ => $"part:{pin.Part}:out"
    };

    private static string ChipPoint(string part, string pin) => $"part:{part}:pin:{pin}";

    private static string In(BoardPart p, int i) => $"part:{p.Id}:in:{i}";

    public static List<BoardPin> Pins(IEnumerable<BoardPart> parts, IReadOnlyList<BoardWire> wires,
        IReadOnlyList<string> sources, IReadOnlyList<string> sinks)
    {
        var pins = new List<BoardPin>();
        void Terminals(IReadOnlyList<string> nets, BoardPinKind kind, float u)
        {
            for (int i = 0; i < nets.Count; i++)
                pins.Add(new BoardPin(kind, "", 0, nets[i], new Vector2(u, ((nets.Count - 1) / 2f - i) * 0.05f)));
        }
        Terminals(sources, BoardPinKind.Source, -TerminalU);
        Terminals(sinks, BoardPinKind.Sink, TerminalU);

        var used = wires.SelectMany(w => new[] { w.A, w.B }).ToHashSet();
        foreach (var p in parts)
        {
            if (p.X < 0 || p.Y < 0) continue;
            if (p.Kind == BoardPartKind.Chip)
            {
                if (p.Shape is not { } shape) continue;
                var places = ChipLayout.Pins(shape.Width, shape.Height, p.Turn);
                for (int i = 0; i < Math.Min(places.Count, shape.Pins.Count); i++)
                    pins.Add(new BoardPin(shape.Pins[i].Way switch { ChipPinWay.Power => BoardPinKind.Power, ChipPinWay.Out => BoardPinKind.Out, _ => BoardPinKind.In },
                        p.Id, i, shape.Pins[i].Id, Center(p) + places[i]));
                continue;
            }
            var c = CellCenter(p.X, p.Y);
            int inputs = !Takes(p.Kind) ? 0 : p.Kind is BoardPartKind.Latch or BoardPartKind.Comparator ? 2 : 1;
            // And and Or show their wired inputs and one more.
            if (Many(p.Kind))
                for (int i = 0; i < 4; i++)
                    if (used.Contains(In(p, i))) inputs = Math.Min(4, i + 2);
            var (turnsIn, turnsOut) = Mechanical(p.Kind);
            for (int i = 0; i < inputs; i++)
                pins.Add(new BoardPin(BoardPinKind.In, p.Id, i, "",
                    c + new Vector2(-0.048f, ((inputs - 1) / 2f - i) * Math.Min(0.028f, 0.07f / inputs)), turnsIn));
            if (Powered(p.Kind)) pins.Add(new BoardPin(BoardPinKind.Power, p.Id, 0, "", c + new Vector2(0f, 0.04f)));
            if (p.Kind != BoardPartKind.Actuator) pins.Add(new BoardPin(BoardPinKind.Out, p.Id, 0, "", c + new Vector2(0.048f, 0f), turnsOut));
        }
        return pins;
    }

    public static BoardPin? PinAt(IEnumerable<BoardPin> pins, Vector2 at)
    {
        BoardPin? best = null;
        float near = PinRadius;
        foreach (var pin in pins)
        {
            float distance = Vector2.Distance(pin.At, at);
            if (distance <= near) (best, near) = (pin, distance);
        }
        return best;
    }

    /// <summary>The wire passing under a point, or null.</summary>
    public static BoardWire? WireAt(IReadOnlyList<BoardPin> pins, IEnumerable<BoardWire> wires, Vector2 at)
    {
        var places = pins.ToDictionary(p => Point(in p), p => p.At);
        BoardWire? best = null;
        float near = WireRadius;
        foreach (var wire in wires)
        {
            if (!places.TryGetValue(wire.A, out var a) || !places.TryGetValue(wire.B, out var b)) continue;
            var along = b - a;
            float f = Math.Clamp(Vector2.Dot(at - a, along) / MathF.Max(1e-9f, along.LengthSquared()), 0f, 1f);
            float distance = Vector2.Distance(a + along * f, at);
            if (distance <= near) (best, near) = (wire, distance);
        }
        return best;
    }

    /// <summary>The board's wires; one wired only by net names gets the wires those names mean.</summary>
    public static List<BoardWire> Wires(IEnumerable<BoardPart> parts, List<BoardWire>? wires,
        IReadOnlyList<string> sources, IReadOnlyList<string> sinks)
    {
        if (wires != null) return wires;
        var nets = new Dictionary<string, List<string>>();
        void On(string net, string point)
        {
            if (net.Length == 0) return;
            if (!nets.TryGetValue(net, out var points)) nets[net] = points = new();
            points.Add(point);
        }
        foreach (var net in sources) On(net, "src:" + net);
        foreach (var net in sinks) On(net, "sink:" + net);
        foreach (var p in parts)
        {
            On(p.Out, $"part:{p.Id}:out");
            On(p.Power, $"part:{p.Id}:pw");
            for (int i = 0; i < p.In.Count; i++) On(p.In[i], In(p, i));
            foreach (var (pin, net) in p.Pins) On(net, ChipPoint(p.Id, pin));
        }
        return nets.Values.SelectMany(points => points.Skip(1).Select(b => new BoardWire { A = points[0], B = b })).ToList();
    }

    /// <summary>What the node on each point is called; empty for a point nothing is wired to.</summary>
    public static Func<string, string> Nets(IReadOnlyList<BoardWire> wires)
    {
        wires = wires.Where(Carries).ToList();
        var nodes = new WireNodes(wires.Select(w => (w.A, w.B)));
        var points = wires.SelectMany(w => new[] { w.A, w.B }).ToHashSet();

        // A node goes by a control's name if one is on it, else a lamp's, else its own.
        var names = new Dictionary<string, string>();
        foreach (var prefix in new[] { "src:", "sink:" })
            foreach (var point in points.Where(p => p.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
                names.TryAdd(nodes.Root(point), point[prefix.Length..]);
        return point => !points.Contains(point) ? ""
            : names.TryGetValue(nodes.Root(point), out var name) ? name : "node " + nodes.Root(point);
    }

    /// <summary>
    /// The wiring as <see cref="LogicBoard"/> reads it: the parts with each pin's node written in as its net, and which
    /// node each terminal is wired into.
    /// </summary>
    public static (List<BoardPart> Parts, Dictionary<string, string> Aliases) Compile(IEnumerable<BoardPart>? parts,
        IReadOnlyList<BoardWire> wires)
    {
        wires = wires.Where(Carries).ToList();
        var net = Nets(wires);
        var aliases = new Dictionary<string, string>();
        foreach (var point in wires.SelectMany(w => new[] { w.A, w.B }))
            if (!point.StartsWith("part:", StringComparison.Ordinal))
                aliases.TryAdd(point[(point.IndexOf(':') + 1)..], net(point));

        var compiled = (parts ?? Array.Empty<BoardPart>()).Select(p => p.Copy()).ToList();
        foreach (var p in compiled)
        {
            p.Out = net($"part:{p.Id}:out");
            p.Power = net($"part:{p.Id}:pw");
            if (p.Kind == BoardPartKind.Chip)
            {
                p.Pins = (p.Shape?.Pins ?? new()).Select(pin => (pin.Id, Net: net(ChipPoint(p.Id, pin.Id)))).Where(pin => pin.Net.Length > 0).ToDictionary(pin => pin.Id, pin => pin.Net);
                p.In = new();
                continue;
            }
            p.In = Enumerable.Range(0, 4).Select(i => net(In(p, i))).ToList();
            if (Many(p.Kind)) p.In.RemoveAll(n => n.Length == 0);
            else while (p.In.Count > 0 && p.In[^1].Length == 0) p.In.RemoveAt(p.In.Count - 1);
        }
        return (compiled, aliases);
    }

    /// <summary>Puts a new, unwired part in a cell, under its own name if that is free.</summary>
    public static bool Place(ref List<BoardPart> parts, BoardPart part, int x, int y)
    {
        var list = Laid(parts);
        if (!Free(list, part, x, y)) return false;
        var added = part.Copy();
        (added.X, added.Y) = (x, y);
        string stem = added.Id.Length > 0 ? added.Id : added.Kind.ToString().ToLowerInvariant();
        added.Id = stem;
        for (int n = 2; list.Any(p => p.Id == added.Id); n++) added.Id = $"{stem}_{n}";
        added.In = new();
        added.Pins = new();
        added.Out = added.Power = "";
        list.Add(added);
        parts = list;
        return true;
    }

    /// <summary>Takes a part off the board, with the wires on its pins.</summary>
    public static BoardPart? Take(ref List<BoardPart> parts, ref List<BoardWire> wires, string id)
    {
        var list = Laid(parts);
        var part = list.FirstOrDefault(p => p.Id == id);
        if (part == null) return null;
        list.Remove(part);
        string prefix = $"part:{id}:";
        wires = wires.Where(w => !w.A.StartsWith(prefix, StringComparison.Ordinal) && !w.B.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        parts = list;
        return part;
    }

    /// <summary>Whether a wire joins its two pins: no end is loose.</summary>
    public static bool Carries(BoardWire wire) => !wire.LooseA && !wire.LooseB;

    /// <summary>A wire end on this pin has to be soldered. A machine's terminals are hooks, which hold a wire by themselves, and an axle slots in.</summary>
    public static bool NeedsSolder(in BoardPin pin) => !pin.Mechanical && pin.Kind is not (BoardPinKind.Source or BoardPinKind.Sink);

    /// <summary>Lays a wire between two pins, loose until its ends are soldered, or an axle between two mechanical ones. False if it is already there, or if only one of them is mechanical.</summary>
    public static bool Lay(ref List<BoardWire> wires, BoardPin a, BoardPin b)
    {
        string from = Point(in a), to = Point(in b);
        if (a.Mechanical != b.Mechanical) return false;
        if (from == to || wires.Any(w => w.A == from && w.B == to || w.A == to && w.B == from)) return false;
        wires = new List<BoardWire>(wires) 
        {
            new() { A = from, B = to, LooseA = NeedsSolder(in a), LooseB = NeedsSolder(in b) }
        };
        return true;
    }

    /// <summary>Loose wire ends lying on a pin.</summary>
    public static int LooseEnds(IEnumerable<BoardWire> wires, BoardPin pin)
    {
        string point = Point(in pin);
        return wires.Count(w => w.A == point && w.LooseA || w.B == point && w.LooseB);
    }

    /// <summary>Solders every loose wire end on a pin. False if there is none.</summary>
    public static bool Solder(ref List<BoardWire> wires, BoardPin pin)
    {
        if (LooseEnds(wires, pin) == 0) return false;
        string point = Point(in pin);
        wires = wires.Select(w => new BoardWire
        {
            A = w.A, B = w.B, LooseA = w.LooseA && w.A != point, LooseB = w.LooseB && w.B != point
        }).ToList();
        return true;
    }

    /// <summary>Cuts every wire on a pin.</summary>
    public static bool CutPin(ref List<BoardWire> wires, BoardPin pin)
    {
        string point = Point(in pin);
        var left = wires.Where(w => w.A != point && w.B != point).ToList();
        if (left.Count == wires.Count) return false;
        wires = left;
        return true;
    }

    /// <summary>Cuts one wire.</summary>
    public static void CutWire(ref List<BoardWire> wires, BoardWire wire) => wires = wires.Where(w => w != wire).ToList();
}

using System.Numerics;
using Asswipe.Shared.Components.Machines;

namespace Asswipe.Shared.Machines;

/// <summary>A point wires join: a part's input, power or output pin, or a terminal at the board's edge.</summary>
public enum BoardPinKind : byte { In, Power, Out, Source, Sink }

/// <summary>
/// One pin. <see cref="Part"/> is the part's id (empty for a terminal); <see cref="Index"/> the input number (for And and
/// Or, one past the last is "add an input"); <see cref="Net"/> the terminal's net. <see cref="At"/> is on the board's
/// plane: metres right and up of its middle.
/// </summary>
public readonly record struct BoardPin(BoardPinKind Kind, string Part, int Index, string Net, Vector2 At);

/// <summary>
/// Changes to a logic board made with hands and tools. Every change returns a new list and leaves the old one alone.
/// Terminals are the machine's doodads: sources (controls, readers) on the left, sinks (lamps, gauges) on the right.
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

    private static bool Takes(BoardPartKind kind) => kind != BoardPartKind.Source;
    private static bool Many(BoardPartKind kind) => kind is BoardPartKind.And or BoardPartKind.Or;

    /// <summary>Copies the parts, giving each one without a place the first free cell.</summary>
    public static List<BoardPart> Laid(IEnumerable<BoardPart>? parts)
    {
        var list = parts?.Select(p => p.Copy()).ToList() ?? new();
        var used = list.Where(p => p.X >= 0 && p.Y >= 0).Select(p => (p.X, p.Y)).ToHashSet();
        int next = 0;
        foreach (var part in list.Where(p => p.X < 0 || p.Y < 0))
        {
            while (next < Columns * Rows && used.Contains((next % Columns, next / Columns))) next++;
            if (next >= Columns * Rows) break; // more parts than cells: the rest stay off the board
            (part.X, part.Y) = (next % Columns, next / Columns);
            used.Add((part.X, part.Y));
        }
        return list;
    }

    public static BoardPart? PartAt(IEnumerable<BoardPart> parts, int x, int y) => parts.FirstOrDefault(p => p.X == x && p.Y == y);

    public static List<BoardPin> Pins(IEnumerable<BoardPart> parts, IReadOnlyList<string> sources, IReadOnlyList<string> sinks)
    {
        var pins = new List<BoardPin>();
        void Terminals(IReadOnlyList<string> nets, BoardPinKind kind, float u)
        {
            for (int i = 0; i < nets.Count; i++)
                pins.Add(new BoardPin(kind, "", 0, nets[i], new Vector2(u, ((nets.Count - 1) / 2f - i) * 0.05f)));
        }
        Terminals(sources, BoardPinKind.Source, -TerminalU);
        Terminals(sinks, BoardPinKind.Sink, TerminalU);

        foreach (var p in parts)
        {
            if (p.X < 0 || p.Y < 0) continue;
            var c = CellCenter(p.X, p.Y);
            int inputs = !Takes(p.Kind) ? 0
                : p.Kind is BoardPartKind.Latch or BoardPartKind.Comparator ? 2
                : Many(p.Kind) ? Math.Min(4, p.In.Count + 1)
                : 1;
            for (int i = 0; i < inputs; i++)
                pins.Add(new BoardPin(BoardPinKind.In, p.Id, i, "",
                    c + new Vector2(-0.048f, ((inputs - 1) / 2f - i) * Math.Min(0.028f, 0.07f / inputs))));
            pins.Add(new BoardPin(BoardPinKind.Power, p.Id, 0, "", c + new Vector2(0f, 0.04f)));
            if (p.Kind != BoardPartKind.Actuator) pins.Add(new BoardPin(BoardPinKind.Out, p.Id, 0, "", c + new Vector2(0.048f, 0f)));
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

    /// <summary>The net on a pin; empty when nothing is connected to it.</summary>
    public static string NetOn(IEnumerable<BoardPart> parts, in BoardPin pin)
    {
        if (pin.Kind is BoardPinKind.Source or BoardPinKind.Sink) return pin.Net;
        string id = pin.Part;
        var part = parts.FirstOrDefault(p => p.Id == id);
        if (part == null) return "";
        return pin.Kind switch
        {
            BoardPinKind.Out => part.Out,
            BoardPinKind.Power => part.Power,
            _ => pin.Index < part.In.Count ? part.In[pin.Index] : ""
        };
    }

    /// <summary>Puts a new part in a cell, under its own name if that is free.</summary>
    public static bool Place(ref List<BoardPart> parts, BoardPart part, int x, int y)
    {
        var list = Laid(parts);
        if (PartAt(list, x, y) != null) return false;
        var added = part.Copy();
        (added.X, added.Y) = (x, y);
        string stem = added.Id.Length > 0 ? added.Id : added.Kind.ToString().ToLowerInvariant();
        added.Id = stem;
        for (int n = 2; list.Any(p => p.Id == added.Id); n++) added.Id = $"{stem}_{n}";
        added.In = new();
        added.Out = added.Power = "";
        list.Add(added);
        parts = list;
        return true;
    }

    /// <summary>Takes a part off the board; wires from its output go with it.</summary>
    public static BoardPart? Take(ref List<BoardPart> parts, string id)
    {
        var list = Laid(parts);
        var part = list.FirstOrDefault(p => p.Id == id);
        if (part == null) return null;
        list.Remove(part);
        if (part.Out.Length > 0 && !list.Any(p => p.Out == part.Out)) Rename(list, part.Out, "");
        parts = list;
        return part;
    }

    /// <summary>
    /// Wires two pins: one must give a signal (an output or a source terminal) and the other take one. A lamp or gauge
    /// can only be fed by a part's output. Returns why not, or null.
    /// </summary>
    public static string? Solder(ref List<BoardPart> parts, BoardPin a, BoardPin b)
    {
        static bool Gives(BoardPin p) => p.Kind is BoardPinKind.Out or BoardPinKind.Source;
        if (Gives(a) == Gives(b)) return "A wire runs from an output to an input.";
        var (from, to) = Gives(a) ? (a, b) : (b, a);

        var list = Laid(parts);
        var driver = list.FirstOrDefault(p => p.Id == from.Part);
        if (from.Kind == BoardPinKind.Out && driver == null) return "That part is gone.";

        if (to.Kind == BoardPinKind.Sink)
        {
            if (driver == null) return "A lamp or gauge needs a part between it and the control.";
            // The driver's wire takes the terminal's name, so everything already on it follows.
            if (driver.Out.Length > 0) Rename(list, driver.Out, to.Net);
            driver.Out = to.Net;
            parts = list;
            return null;
        }

        var target = list.FirstOrDefault(p => p.Id == to.Part);
        if (target == null) return "That part is gone.";
        string net = from.Net;
        if (driver != null)
        {
            if (driver.Out.Length == 0) driver.Out = driver.Id;
            net = driver.Out;
        }

        if (to.Kind == BoardPinKind.Power) target.Power = net;
        else if (Many(target.Kind))
        {
            if (to.Index < target.In.Count) target.In[to.Index] = net;
            else target.In.Add(net);
        }
        else
        {
            while (target.In.Count <= to.Index) target.In.Add("");
            target.In[to.Index] = net;
        }
        parts = list;
        return null;
    }

    /// <summary>Cuts the wires at a pin.</summary>
    public static bool Cut(ref List<BoardPart> parts, BoardPin pin)
    {
        var list = Laid(parts);
        string net = NetOn(list, in pin);
        if (net.Length == 0) return false;
        var part = list.FirstOrDefault(p => p.Id == pin.Part);
        switch (pin.Kind)
        {
            case BoardPinKind.In:
                if (Many(part!.Kind)) part.In.RemoveAt(pin.Index);
                else { part.In[pin.Index] = ""; Trim(part); }
                break;
            case BoardPinKind.Power:
                part!.Power = "";
                break;
            case BoardPinKind.Out:
                part!.Out = "";
                if (!list.Any(p => p.Out == net)) Rename(list, net, "");
                break;
            case BoardPinKind.Source:
                if (!list.Any(p => p.Power == net || p.In.Contains(net))) return false;
                Rename(list, net, "");
                break;
            case BoardPinKind.Sink:
                var drivers = list.Where(p => p.Out == net).ToList();
                if (drivers.Count == 0) return false;
                foreach (var driver in drivers) driver.Out = driver.Id;
                // Whatever else read the lamp's wire now reads the first of them.
                foreach (var p in list)
                {
                    for (int i = 0; i < p.In.Count; i++)
                        if (p.In[i] == net) p.In[i] = drivers[0].Id;
                    if (p.Power == net) p.Power = drivers[0].Id;
                }
                break;
        }
        parts = list;
        return true;
    }

    private static void Rename(List<BoardPart> parts, string from, string to)
    {
        foreach (var p in parts)
        {
            if (p.Out == from) p.Out = to;
            if (p.Power == from) p.Power = to;
            if (to.Length == 0 && Many(p.Kind)) p.In.RemoveAll(n => n == from);
            for (int i = 0; i < p.In.Count; i++)
                if (p.In[i] == from) p.In[i] = to;
            Trim(p);
        }
    }

    private static void Trim(BoardPart p)
    {
        while (p.In.Count > 0 && p.In[^1].Length == 0) p.In.RemoveAt(p.In.Count - 1);
    }
}

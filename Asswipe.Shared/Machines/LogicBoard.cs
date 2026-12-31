using Asswipe.Shared.Components.Machines;

namespace Asswipe.Shared.Machines;

/// <summary>
/// The dataflow evaluator of a logic board: no currents and no solving, each net holds one level and each part runs once
/// per tick, after the parts that feed it. A loop is entered at its latch (else at its first part), which then reads
/// last tick's level. Two parts driving one net: the higher level wins.
/// </summary>
public sealed class LogicBoard
{
    /// <summary>An amplifier puts out no more than this, so one feeding itself stops somewhere.</summary>
    public const float MostAmplified = 100f;
    /// <summary>No net goes above this: whole numbers (cards, notes, money) stay exact up to here.</summary>
    public const float MaxLevel = 16_777_216f;
    /// <summary>A powered part needs at least this on its power net.</summary>
    public const float PowerMinimum = 1f;

    private readonly BoardPart[] _parts;
    public IReadOnlyList<BoardPart> Parts => _parts;
    private readonly BoardPart[] _order;
    private readonly HashSet<BoardPart> _on = new(); // latches that are set, actuators and pulses whose input is true
    private Dictionary<string, float> _levels = new();
    private readonly IReadOnlyDictionary<string, string>? _aliases; // a terminal's name -> the node it is wired into

    /// <summary>A loop with no latch in it was found (it still runs, a tick late).</summary>
    public bool HasUnlatchedLoop { get; private set; }

    public LogicBoard(IEnumerable<BoardPart>? parts, IReadOnlyDictionary<string, string>? aliases = null)
    {
        _aliases = aliases;
        _parts = parts?.ToArray() ?? Array.Empty<BoardPart>();
        _order = Order();
    }

    public float Level(string net) => _levels.GetValueOrDefault(Node(net));

    private string Node(string net) => _aliases != null && _aliases.TryGetValue(net, out var node) ? node : net;

    /// <summary>
    /// One tick. <paramref name="inputs"/> are the levels the doodads drive. Adds the nets that changed to
    /// <paramref name="changed"/> and the actuators that just came on to <paramref name="fired"/>.
    /// </summary>
    public void Step(IReadOnlyDictionary<string, float> inputs, List<(string Net, float Level, float Previous)>? changed = null,
        List<BoardPart>? fired = null)
    {
        var next = new Dictionary<string, float>(_levels);
        var written = new HashSet<string>();
        var driven = new HashSet<string>();
        foreach (var (net, level) in inputs)
        {
            driven.Add(Node(net));
            Drive(next, written, Node(net), level);
        }
        // A net no doodad or part drives any more falls to 0.
        foreach (var net in _levels.Keys)
            if (!driven.Contains(net) && !_parts.Any(p => p.Out == net)) next.Remove(net);

        foreach (var part in _order)
        {
            bool powered = part.Power.Length == 0 || next.GetValueOrDefault(part.Power) >= PowerMinimum;
            float a = In(next, part, 0);
            bool high = a >= part.Threshold;
            float level = 0f;
            switch (part.Kind)
            {
                case BoardPartKind.Source: level = part.Value; break;
                case BoardPartKind.Amplifier: level = Math.Clamp(a * part.Value, -MostAmplified, MostAmplified); break;
                case BoardPartKind.Attenuator: 
                    // One that divides by less than 1 amplifies too.
                    float most = MathF.Max(MathF.Abs(a), MostAmplified);
                    level = part.Value != 0f ? Math.Clamp(a / part.Value, -most, most) : 0f;
                    break;
                case BoardPartKind.Window: level = a >= part.Min && a <= part.Max ? a : 0f; break;
                case BoardPartKind.Clamp: level = Math.Clamp(a, part.Min, Math.Max(part.Min, part.Max)); break;
                case BoardPartKind.Not: level = high ? 0f : part.High; break;
                case BoardPartKind.And:
                    level = part.In.Count > 0 && part.In.All(n => next.GetValueOrDefault(n) >= part.Threshold) ? part.High : 0f;
                    break;
                case BoardPartKind.Or:
                    level = part.In.Any(n => next.GetValueOrDefault(n) >= part.Threshold) ? part.High : 0f;
                    break;
                case BoardPartKind.Comparator:
                    level = a >= (part.In.Count > 1 ? In(next, part, 1) : part.Value) ? part.High : 0f;
                    break;
                case BoardPartKind.Latch:
                    if (!powered || In(next, part, 1) >= part.Threshold) _on.Remove(part); // reset wins
                    else if (high) _on.Add(part);
                    level = _on.Contains(part) ? part.High : 0f;
                    break;
                case BoardPartKind.Pulse:
                    if (!powered || !high) _on.Remove(part);
                    else if (_on.Add(part)) level = part.High;
                    break;
                // The mechanical side has the same levels, in newtons.
                case BoardPartKind.Motor or BoardPartKind.Gear: level = Math.Clamp(a * part.Value, -MostAmplified, MostAmplified); break;
                case BoardPartKind.Dynamo: level = a * Math.Clamp(part.Value, 0f, 1f); break;
                case BoardPartKind.PositionSensor: level = a; break;
                case BoardPartKind.Clutch: level = Math.Min(a, part.Max); break;
                case BoardPartKind.Spring: level = a >= part.Min ? a : 0f; break;
                case BoardPartKind.Actuator:
                    if (!powered || !high) _on.Remove(part);
                    else if (_on.Add(part)) fired?.Add(part);
                    level = a;
                    break;
            }
            if (part.Out.Length > 0) Drive(next, written, part.Out, powered ? level : 0f);
        }

        if (changed != null)
            foreach (var net in next.Keys.Union(_levels.Keys))
            {
                float now = next.GetValueOrDefault(net), was = _levels.GetValueOrDefault(net);
                if (MathF.Abs(now - was) > 1e-3f) changed.Add((net, now, was));
            }
        _levels = next;
    }

    private static float In(Dictionary<string, float> levels, BoardPart part, int i) =>
        i < part.In.Count ? levels.GetValueOrDefault(part.In[i]) : 0f;

    private static void Drive(Dictionary<string, float> levels, HashSet<string> written, string net, float level)
    {
        level = float.IsFinite(level) ? Math.Clamp(level, -MaxLevel, MaxLevel) : 0f;
        if (written.Add(net) || level > levels[net]) levels[net] = level;
    }

    private BoardPart[] Order()
    {
        var waiting = _parts.ToList();
        var order = new List<BoardPart>(waiting.Count);
        bool Feeds(BoardPart from, BoardPart to) => from.Out.Length > 0 && (to.In.Contains(from.Out) || to.Power == from.Out);
        while (waiting.Count > 0)
        {
            var next = waiting.FirstOrDefault(p => !waiting.Any(other => Feeds(other, p)));
            if (next == null)
            {
                next = waiting.FirstOrDefault(p => p.Kind == BoardPartKind.Latch);
                if (next == null) { next = waiting[0]; HasUnlatchedLoop = true; }
            }
            waiting.Remove(next);
            order.Add(next);
        }
        return order.ToArray();
    }

    /// <summary>The level a control at <paramref name="position"/> (0..1) puts out; with no map, 0 to 1.2.</summary>
    public static float Map(IReadOnlyList<LevelPoint>? map, float position)
    {
        if (map == null || map.Count == 0) return position * 1.2f;
        if (position <= map[0].At) return map[0].Level;
        for (int i = 1; i < map.Count; i++)
        {
            LevelPoint from = map[i - 1], to = map[i];
            if (position <= to.At)
                return to.At > from.At ? from.Level + (to.Level - from.Level) * (position - from.At) / (to.At - from.At) : to.Level;
        }
        return map[^1].Level;
    }

    /// <summary>Where a control stands, 0..1: pressed or not for a button or switch, else how far along its travel.</summary>
    public static float Position(in MachineControlComponent c)
    {
        if (c.Kind is ControlKind.Button or ControlKind.Switch) return c.Pressed ? 1f : 0f;
        return c.Max > c.Min ? Math.Clamp((c.Value - c.Min) / (c.Max - c.Min), 0f, 1f) : 0f;
    }
}

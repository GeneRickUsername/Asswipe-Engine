using System.Globalization;
using System.Text;
using Asswipe.Shared.Components.Machines;

namespace Asswipe.Shared.Machines;

/// <summary>Writes a logic board the way machine prototypes hold one, so a saved board can be pasted straight in.</summary>
public static class BoardYaml
{
    public static string Write(IEnumerable<BoardPart> parts, IEnumerable<BoardWire>? wires = null)
    {
        var defaults = new BoardPart();
        var text = new StringBuilder("  - type: Board\n    parts:\n");
        foreach (var p in parts)
        {
            var fields = new List<string> { $"id: {Quote(p.Id)}", $"kind: {p.Kind}" };
            if (p.In.Count > 0) fields.Add($"in: [{string.Join(", ", p.In.Select(Quote))}]");
            if (p.Out.Length > 0) fields.Add($"out: {Quote(p.Out)}");
            void Number(string name, float value, float usual)
            {
                if (value != usual) fields.Add($"{name}: {value.ToString("R", CultureInfo.InvariantCulture)}");
            }
            Number("value", p.Value, defaults.Value);
            Number("min", p.Min, defaults.Min);
            Number("max", p.Max, defaults.Max);
            Number("threshold", p.Threshold, defaults.Threshold);
            Number("high", p.High, defaults.High);
            if (p.Chip.Length > 0) fields.Add($"chip: {Quote(p.Chip)}");
            if (p.Turn != 0) fields.Add($"turn: {p.Turn}");
            if (p.Pins.Count > 0) fields.Add($"pins: {{ {string.Join(", ", p.Pins.Select(pin => $"{Quote(pin.Key)}: {Quote(pin.Value)}"))} }}");
            if (p.Power.Length > 0) fields.Add($"power: {Quote(p.Power)}");
            if (p.X >= 0 && p.Y >= 0) fields.Add($"x: {p.X}, y: {p.Y}");
            text.Append("    - { ").AppendJoin(", ", fields).Append(" }\n");
        }
        if (wires != null)
        {
            var runs = wires.ToList();
            text.Append(runs.Count == 0 ? "    wires: []\n" : "    wires:\n");
            foreach (var w in runs) text.Append($"    - {{ a: {Quote(w.A)}, b: {Quote(w.B)}{(w.LooseA ? ", looseA: true" : "")}{(w.LooseB ? ", looseB: true" : "")} }}\n");
        }
        return text.ToString();
    }

    private static string Quote(string s) =>
        s.Length > 0 && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? s : $"'{s.Replace("'", "''")}'";
}

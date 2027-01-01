using Asswipe.Shared.Animation;

namespace Asswipe.Shared.YAML;

/// <summary>Sets single fields of a component in the file that defines an entity. The other fields and the comments stay as they are.</summary>
public static class EntityFieldAuthoring
{
    /// <summary>The block of <paramref name="component"/> (its lines, with the <c>- type:</c> one first) with these fields in it.</summary>
    public static List<string> Merge(IReadOnlyList<string> block, string component, int indent, IReadOnlyDictionary<string, string> fields)
    {
        string item = new(' ', indent), field = new(' ', indent + 2);
        var lines = block.Count > 0 ? block.ToList() : new List<string> { $"{item}- type: {component}" };
        foreach (var (name, value) in fields)
        {
            int at = lines.FindIndex(l => l.StartsWith($"{field}{name}:", StringComparison.Ordinal));
            if (at < 0) { lines.Insert(1, $"{field}{name}: {value}"); continue; }
            int note = lines[at].IndexOf(" #", StringComparison.Ordinal);
            string kept = note < 0 ? string.Empty : lines[at][lines[at][..note].TrimEnd().Length..];
            lines[at] = $"{field}{name}: {value}{kept}";
        }
        return lines;
    }

    /// <summary>Returns the file, and what it holds now in <paramref name="text"/>.</summary>
    /// <param name="inherited">What the entity has of its parent's component. One of its own stands in for that, so it starts with the same.</param>
    /// <exception cref="InvalidOperationException">No file defines the entity.</exception>
    public static string Save(string entityId, string component, IReadOnlyDictionary<string, string> fields,
        IReadOnlyDictionary<string, object>? inherited, out string text)
    {
        string path = EntityComponentAuthoring.FindEntityFile(PoseAuthoring.ResolveSourcePrototypesDirectory(), entityId)
            ?? throw new InvalidOperationException($"No prototype file defines '{entityId}'.");
        var all = File.ReadAllText(path).Replace("\r\n", "\n").Split('\n').ToList();
        var block = new List<string>();
        if (IkConstraintAuthoring.TryFindEntity(all, entityId, out var doc) && IkConstraintAuthoring.TryFindComponent(all, doc, component, out var found))
            block = all.GetRange(found.Start, found.End - found.Start);
        if (block.Count == 0 && inherited != null)
        {
            var whole = inherited.Where(f => f.Value is string or ValueType).ToDictionary(f => f.Key, f => FormatScalar(f.Value));
            foreach (var (name, value) in fields) whole[name] = value;
            fields = whole;
        }
        return EntityComponentAuthoring.Save(entityId, component, indent => Merge(block, component, indent, fields), string.Empty, () => string.Empty, out text);
    }

    private static string FormatScalar(object value) => value switch
    {
        bool b => b ? "true" : "false",
        string s => QuoteIfNeeded(s),
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
    };

    private static string QuoteIfNeeded(string s)
    {
        if (s.Length == 0 || char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1])
            || s.IndexOfAny([':', '#', '\n', '\r', '"', '\'', '[', ']', '{', '}', ',']) >= 0)
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r") + "\"";
        return s;
    }
}

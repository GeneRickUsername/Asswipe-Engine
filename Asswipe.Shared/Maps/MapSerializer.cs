using System.Collections;
using System.Globalization;
using System.Text;
using Asswipe.Shared.Components.Maps;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Maps;

/// <summary>
/// Reads and writes <see cref="MapDocument"/> YAML. Component overrides are kept as raw YAML values, so fields and
/// components this code knows nothing about survive a load and save. Writing is hand-formatted (one flow mapping per
/// component, groups and entities in uid order) so saved maps diff cleanly. Files without <c>meta</c> (format 1) load too.
/// </summary>
public static class MapSerializer
{
    private sealed class FileData
    {
        public MetaData? Meta { get; set; }
        public List<GroupData>? Entities { get; set; }
    }

    private sealed class MetaData
    {
        public int Format { get; set; }
        public int NextUid { get; set; }
    }

    private sealed class GroupData
    {
        public string? Proto { get; set; }
        public List<EntryData>? Entities { get; set; }
    }

    private sealed class EntryData
    {
        public int Uid { get; set; }
        public List<Dictionary<string, object>>? Components { get; set; }
    }

    private static readonly Lazy<IDeserializer> Deserializer = new(() => new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build());

    public static MapDocument Parse(string yaml)
    {
        var doc = new MapDocument();
        if (string.IsNullOrWhiteSpace(yaml)) return doc;
        var file = Deserializer.Value.Deserialize<FileData>(yaml);
        if (file == null) return doc;

        int format = file.Meta?.Format ?? 1;
        if (format == 2 || format > MapDocument.CurrentFormat)
            throw new InvalidDataException($"Map format {format} is not supported (this build reads format {MapDocument.CurrentFormat}).");
        doc.Format = format;

        var used = new HashSet<int>();
        var unnumbered = new List<MapEntity>();
        foreach (var group in file.Entities ?? new())
            foreach (var entry in group.Entities ?? new())
            {
                var e = new MapEntity { Uid = entry.Uid, Proto = group.Proto ?? string.Empty };
                e.Components.AddRange(entry.Components ?? new());
                doc.Entities.Add(e);
                if (e.Uid <= 0) unnumbered.Add(e);
                else if (!used.Add(e.Uid)) throw new InvalidDataException($"Two entities have uid {e.Uid}.");
            }

        doc.NextUid = Math.Max(Math.Max(1, file.Meta?.NextUid ?? 1), used.Count == 0 ? 1 : used.Max() + 1);
        foreach (var e in unnumbered) e.Uid = doc.NextUid++;
        doc.Entities.Sort((a, b) => a.Uid.CompareTo(b.Uid));
        return doc;
    }

    public static MapDocument Load(string path) => Parse(File.ReadAllText(path));

    public static bool TryLoad(string path, out MapDocument doc, out string error)
    {
        doc = new MapDocument();
        error = string.Empty;
        try
        {
            if (!File.Exists(path)) { error = $"Map file not found: '{path}'"; return false; }
            doc = Load(path);
            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not read map '{path}': {ex.GetBaseException().Message}";
            return false;
        }
    }

    public static string Write(MapDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Asswipe map (format {MapDocument.CurrentFormat}): entities grouped by prototype, each with a uid unique in this map and the");
        sb.AppendLine("# component fields that differ from the prototype. Vectors are [x, y, z]; rotations are Euler degrees [pitch, yaw, roll].");
        sb.AppendLine($"meta: {{ format: {MapDocument.CurrentFormat}, nextUid: {doc.NextUid} }}");
        sb.AppendLine("entities:");
        foreach (var group in doc.Entities.OrderBy(e => e.Uid).GroupBy(e => e.Proto))
        {
            sb.AppendLine($"- proto: {Value(group.Key)}");
            sb.AppendLine("  entities:");
            foreach (var e in group)
            {
                sb.AppendLine($"  - uid: {e.Uid}");
                if (e.Components.Count == 0) continue;
                sb.AppendLine("    components:");
                foreach (var c in e.Components)
                    sb.AppendLine($"    - {Value(c)}");
            }
        }
        return sb.ToString();
    }

    /// <summary>One entity on a line, to see whether it changed.</summary>
    public static string Write(MapEntity entity) => entity.Proto + " " + string.Join(" ", entity.Components.Select(Value));

    private static string Value(object? value)
    {
        switch (value)
        {
            case null: return "~";
            case string s: return Scalar(s);
            case IDictionary map:
                return "{ " + string.Join(", ", map.Keys.Cast<object>().Select(k => $"{Value(k)}: {Value(map[k])}")) + " }";
            case IEnumerable list:
                return "[" + string.Join(", ", list.Cast<object>().Select(Value)) + "]";
            default: return Scalar(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
        }
    }

    private static string Scalar(string s)
    {
        bool word = s.Length > 0 && (char.IsAsciiLetter(s[0]) || s[0] == '_') && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
                    && !string.Equals(s, "null", StringComparison.OrdinalIgnoreCase);
        if (word || double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return s;
        return Quote(s).Replace("\r", "\\r").Replace("\n", "\\n");
    }

    /// <summary>Peeks a map without instantiating it (map lists).</summary>
    public static (string Name, int Format, int Objects, int PlayerSpawns, string Error) Summarize(string path)
    {
        string fileName = Path.GetFileNameWithoutExtension(path);
        if (!TryLoad(path, out var doc, out string error)) return (fileName, 0, 0, 0, error);
        var settings = doc.Settings;
        int players = doc.Entities.Count(e => e.GetOverride("SpawnPoint", "kind") is string kind
            ? string.Equals(kind, nameof(SpawnKind.Player), StringComparison.OrdinalIgnoreCase)
            : e.Proto == "PlayerSpawn");
        return (string.IsNullOrWhiteSpace(doc.Name) ? fileName : doc.Name, doc.Format, doc.Entities.Count - (settings != null ? 1 : 0), players, string.Empty);
    }
}

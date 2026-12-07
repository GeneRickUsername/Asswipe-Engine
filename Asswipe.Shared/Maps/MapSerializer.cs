using Asswipe.Shared.Components.Movement;
using System.Globalization;
using System.Numerics;
using System.Text;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Maps;

/// <summary>
/// Reads and writes <see cref="MapDocument"/> YAML. Reading goes through YamlDotNet with the project's type converters
/// (vectors, quaternions, ProtoIds); writing is hand-formatted like the other editor writers (one flow mapping per object,
/// invariant numbers) so saved maps diff cleanly.
/// </summary>
public static class MapSerializer
{
    private static readonly Lazy<IDeserializer> Deserializer = new(() =>
    {
        var builder = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties();
        foreach (var t in typeof(MapSerializer).Assembly.GetTypes()
                     .Where(t => typeof(IYamlTypeConverter).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null))
            builder.WithTypeConverter((IYamlTypeConverter)Activator.CreateInstance(t)!);
        return builder.Build();
    });

    private static readonly Lazy<ISerializer> RawSerializer = new(() => new SerializerBuilder().Build());

    public static MapDocument Parse(string yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml)) return new MapDocument();
        var doc = Deserializer.Value.Deserialize<MapDocument>(yaml) ?? new MapDocument();
        doc.Meta ??= new MapInfo();
        doc.Geometry ??= new(); doc.Lanes ??= new(); doc.Zones ??= new(); doc.Spawns ??= new(); doc.Props ??= new(); doc.Entities ??= new();
        foreach (var p in doc.Props) p.Components ??= new();
        foreach (var g in doc.Entities) { g.Entities ??= new(); foreach (var e in g.Entities) e.Components ??= new(); }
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
        var m = doc.Meta;
        sb.AppendLine("# Asswipe map (format 2). Sections: meta, geometry (static boxes), lanes (5-lane combat tracks), zones");
        sb.AppendLine("# (free-roam tank-control boxes), spawns (Player / Enemy / Item), props (any prototype), entities (format-1 groups).");
        sb.AppendLine("# Vectors are [x, y, z]; rotations are Euler degrees [pitch, yaw, roll]; yaw is degrees about +Y.");
        sb.AppendLine("meta:");
        sb.AppendLine($"  format: {MapDocument.CurrentFormat}");
        sb.AppendLine($"  name: {Quote(m.Name)}");
        sb.AppendLine($"  author: {Quote(m.Author)}");
        sb.AppendLine($"  description: {Quote(m.Description)}");
        sb.AppendLine($"  mode: {Quote(m.Mode)}");
        sb.AppendLine($"  killHeight: {F(m.KillHeight)}");

        if (doc.Geometry.Count > 0)
        {
            sb.AppendLine("geometry:");
            foreach (var b in doc.Geometry)
                sb.AppendLine($"- {{ id: {Quote(b.Id)}, tag: {b.Tag}, position: {V(b.Position)}, rotation: {V(b.Rotation)}, size: {V(b.Size)}, color: {V4(b.Color)}, collide: {B(b.Collide)}, visible: {B(b.Visible)} }}");
        }
        if (doc.Lanes.Count > 0)
        {
            sb.AppendLine("lanes:");
            foreach (var l in doc.Lanes)
                sb.AppendLine($"- {{ id: {Quote(l.Id)}, position: {V(l.Position)}, yaw: {F(l.Yaw)}, laneCount: {l.LaneCount}, laneWidth: {F(l.LaneWidth)}, halfLength: {F(l.HalfLength)}{(l.EndMin != LaneEndMode.Auto ? $", endMin: {l.EndMin}" : "")}{(l.EndMax != LaneEndMode.Auto ? $", endMax: {l.EndMax}" : "")} }}");
        }
        if (doc.Zones.Count > 0)
        {
            sb.AppendLine("zones:");
            foreach (var z in doc.Zones)
                sb.AppendLine($"- {{ id: {Quote(z.Id)}, position: {V(z.Position)}, yaw: {F(z.Yaw)}, halfExtents: {V(z.HalfExtents)} }}");
        }
        if (doc.Spawns.Count > 0)
        {
            sb.AppendLine("spawns:");
            foreach (var s in doc.Spawns)
                sb.AppendLine($"- {{ id: {Quote(s.Id)}, kind: {s.Kind}, position: {V(s.Position)}, yaw: {F(s.Yaw)}, team: {s.Team}, prototype: {Quote(s.Prototype)} }}");
        }
        if (doc.Props.Count > 0)
        {
            sb.AppendLine("props:");
            foreach (var p in doc.Props)
            {
                sb.AppendLine($"- id: {Quote(p.Id)}");
                sb.AppendLine($"  proto: {Quote(p.Proto)}");
                sb.AppendLine($"  position: {V(p.Position)}");
                sb.AppendLine($"  rotation: {V(p.Rotation)}");
                sb.AppendLine($"  scale: {V(p.Scale)}");
                if (p.Components.Count > 0)
                {
                    sb.AppendLine("  components:");
                    AppendIndented(sb, RawSerializer.Value.Serialize(p.Components), "  ");
                }
            }
        }
        if (doc.Entities.Count > 0)
        {
            sb.AppendLine("entities:");
            var raw = doc.Entities.Select(g => new Dictionary<string, object>
            {
                ["proto"] = g.Proto,
                ["entities"] = g.Entities.Select(e => new Dictionary<string, object> { ["uid"] = e.Uid, ["components"] = e.Components }).ToList()
            }).ToList();
            AppendIndented(sb, RawSerializer.Value.Serialize(raw), string.Empty);
        }
        return sb.ToString();
    }

    private static void AppendIndented(StringBuilder sb, string yaml, string indent)
    {
        foreach (var line in yaml.Replace("\r\n", "\n").Split('\n'))
            if (line.Length > 0) sb.Append(indent).AppendLine(line);
    }

    private static string B(bool b) => b ? "true" : "false";
    private static string V4(Vector4 v) => $"[{F(v.X)}, {F(v.Y)}, {F(v.Z)}, {F(v.W)}]";

    /// <summary>Peeks the name/format of a map without instantiating it (map lists).</summary>
    public static (string Name, int Format, int Objects, int PlayerSpawns, string Error) Summarize(string path)
    {
        if (!TryLoad(path, out var doc, out string error)) return (Path.GetFileNameWithoutExtension(path), 0, 0, 0, error);
        string name = string.IsNullOrWhiteSpace(doc.Meta.Name) ? Path.GetFileNameWithoutExtension(path) : doc.Meta.Name;
        return (name, doc.Meta.Format, doc.ObjectCount, doc.SpawnsOf(SpawnKind.Player).Count(), string.Empty);
    }

    internal static string Invariant(float v) => v.ToString(CultureInfo.InvariantCulture);
}

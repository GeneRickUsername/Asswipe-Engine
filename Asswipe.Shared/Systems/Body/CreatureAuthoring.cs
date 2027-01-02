using System.Numerics;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Systems.Body;

/// <summary>Writes a creature's body parts (<c>- type: creature</c>) into the file that has them, or into a new one.</summary>
public static class CreatureAuthoring
{
    /// <summary>Where new creatures are saved.</summary>
    public const string Folder = "Creatures";

    public static CreatureJoint Clone(CreatureJoint j) => new()
    {
        Part = j.Part, Bone = j.Bone, Offset = j.Offset, Rotation = OrganShape.Turn(j.Rotation), Scale = j.Scale, Blend = j.Blend, Mirror = j.Mirror, Fits = j.Fits, Shape = Clone(j.Shape), Paint = Clone(j.Paint), Fur = Clone(j.Fur),
    };

    public static List<ClayBall> Clone(IEnumerable<ClayBall> clay) => clay.Select(b => new ClayBall { Bone = b.Bone, At = b.At, Radius = b.Radius }).ToList();

    public static CreaturePaint? Clone(CreaturePaint? p) => p == null ? null : new() { Color = p.Color, Pattern = p.Pattern, PatternColor = p.PatternColor, PatternSize = p.PatternSize };

    public static CreatureFur? Clone(CreatureFur? f) => f == null ? null : new()
    {
        Length = f.Length, Density = f.Density, Clumpiness = f.Clumpiness, Droop = f.Droop, Thickness = f.Thickness, Shells = f.Shells, TipColor = f.TipColor, TipMix = f.TipMix,
    };

    public static List<FurBrushStroke> Clone(IEnumerable<FurBrushStroke> brushes) => brushes.Select(b => new FurBrushStroke
    {
        Bone = b.Bone, LocalPos = b.LocalPos, Radius = b.Radius, LengthScale = b.LengthScale,
    }).ToList();

    public static CreatureHair? Clone(CreatureHair? h) => h == null ? null : new()
    {
        Preset = h.Preset, Length = h.Length, CardWidth = h.CardWidth, CardCount = h.CardCount, Curl = h.Curl, RootColor = h.RootColor, TipColor = h.TipColor, Seed = h.Seed,
    };

    private static string Text(CreatureHair h) =>
        $"{{ preset: {h.Preset}, length: {F(h.Length)}, cardWidth: {F(h.CardWidth)}, cardCount: {h.CardCount}, curl: {F(h.Curl)}, rootColor: {V(h.RootColor)}, tipColor: {V(h.TipColor)}, seed: {h.Seed} }}";

    private static string Text(CreaturePaint p) =>
        $"{{ color: {V(p.Color)}" + (p.Pattern == PaintPattern.None ? " }" : $", pattern: {p.Pattern}, patternColor: {V(p.PatternColor)}, patternSize: {F(p.PatternSize)} }}");

    private static string Text(CreatureFur f) =>
        $"{{ length: {F(f.Length)}, density: {F(f.Density)}, clumpiness: {F(f.Clumpiness)}, droop: {F(f.Droop)}, thickness: {F(f.Thickness)}, shells: {f.Shells}, tipColor: {V(f.TipColor)}, tipMix: {F(f.TipMix)} }}";

    private static string Text(FurBrushStroke b) =>
        $"{{ bone: {b.Bone}, localPos: {V(b.LocalPos)}, radius: {F(b.Radius)}, lengthScale: {F(b.LengthScale)} }}";

    private static string Text(ClayBall b) => $"{{ bone: {b.Bone}, at: {V(b.At)}, radius: {F(b.Radius)} }}";

    public static CreaturePrototype Clone(CreaturePrototype c, string id) => new()
    {
        ID = id, Posed = c.Posed, Body = c.Body, Shape = Clone(c.Shape), Paint = Clone(c.Paint), Fur = Clone(c.Fur), FurBrushes = Clone(c.FurBrushes), Hair = Clone(c.Hair), Parts = c.Parts.Select(Clone).ToList(),
    };

    public static List<string> Lines(CreaturePrototype creature)
    {
        var lines = new List<string> { "- type: creature", $"  id: {creature.ID}", $"  body: {creature.Body.Id}" };
        if (creature.Posed) lines.Insert(2, "  posed: true");
        if (creature.Shape.Count > 0)
        {
            lines.Add("  shape:");
            lines.AddRange(creature.Shape.Select(b => "  - " + Text(b)));
        }
        if (creature.Paint is { } paint) lines.Add("  paint: " + Text(paint));
        if (creature.Fur is { } fur) lines.Add("  fur: " + Text(fur));
        if (creature.FurBrushes.Count > 0)
        {
            lines.Add("  furBrushes:");
            lines.AddRange(creature.FurBrushes.Select(b => "  - " + Text(b)));
        }
        if (creature.Hair is { Active: true } hair) lines.Add("  hair: " + Text(hair));
        if (creature.Parts.Count == 0) { lines.Add("  parts: []"); return lines; }
        lines.Add("  parts:");
        foreach (var j in creature.Parts)
        {
            var fields = new List<string> { $"part: {j.Part.Id}", $"bone: {j.Bone}", $"offset: {V(j.Offset)}" };
            var turn = OrganShape.Turn(j.Rotation);
            if (MathF.Abs(Quaternion.Dot(turn, Quaternion.Identity)) < 0.999999f) fields.Add($"rotation: {Q(turn)}");
            if (j.Scale != 1f) fields.Add($"scale: {F(j.Scale)}");
            fields.Add(j.Fits ? "fits: true" : $"blend: {F(j.Blend)}");
            if (j.Mirror) fields.Add("mirror: true");
            if (j.Shape.Count > 0) fields.Add($"shape: [{string.Join(", ", j.Shape.Select(Text))}]");
            if (j.Paint is { } own) fields.Add("paint: " + Text(own));
            if (j.Fur is { } ownFur) fields.Add("fur: " + Text(ownFur));
            lines.Add("  - { " + string.Join(", ", fields) + " }");
        }
        return lines;
    }

    /// <summary>The text with the creature's lines replaced, or null when it isn't in there. Everything else stays.</summary>
    public static string? Patch(string text, CreaturePrototype creature)
    {
        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var all = text.Replace("\r\n", "\n").Split('\n').ToList();
        for (int start = 0; start < all.Count; start++)
        {
            if (!all[start].StartsWith("- ", StringComparison.Ordinal)) continue;
            int end = start + 1;
            while (end < all.Count && !all[end].StartsWith("- ", StringComparison.Ordinal)) end++;
            if (Scalar("type") != "creature" || !string.Equals(Scalar("id"), creature.ID, StringComparison.OrdinalIgnoreCase)) { start = end - 1; continue; }
            // Blank lines and comments at the end are about what comes next.
            while (end > start + 1 && (all[end - 1].Trim().Length == 0 || all[end - 1].StartsWith('#'))) end--;
            all.RemoveRange(start, end - start);
            all.InsertRange(start, Lines(creature));
            return string.Join(newline, all);

            string? Scalar(string key)
            {
                for (int i = start; i < end; i++)
                    if (all[i].Length > 2 && all[i][2..].StartsWith(key + ":", StringComparison.Ordinal)) return all[i][(key.Length + 3)..].Split(" #")[0].Trim().Trim('"', '\'');
                return null;
            }
        }
        return null;
    }

    /// <summary>The entity of a new creature: like <paramref name="parent"/>, with a body of its own.</summary>
    public static string EntityText(string id, string parent, string meshPath) =>
        $"- type: entity\n  id: {id}\n  parent: {parent}\n  components:\n  - type: LoadMesh\n    meshPath: {Quote(meshPath)}\n";

    /// <summary>Saves a creature that a file has. Returns the file.</summary>
    public static string Save(CreaturePrototype creature)
    {
        string root = PoseAuthoring.ResolveSourcePrototypesDirectory();
        foreach (string path in Directory.EnumerateFiles(root, "*.yml", SearchOption.AllDirectories))
        {
            if (Patch(File.ReadAllText(path), creature) is not { } text) continue;
            File.WriteAllText(path, text);
            // The copy next to the program stays in step.
            string runtime = Path.Combine(Path.GetFullPath(Path.Combine("Assets", "Prototypes")), Path.GetRelativePath(root, path));
            if (Path.GetFullPath(path) != runtime && File.Exists(runtime) && Patch(File.ReadAllText(runtime), creature) is { } copy) File.WriteAllText(runtime, copy);
            return path;
        }
        throw new InvalidOperationException($"No file has the creature '{creature.ID}'.");
    }

    /// <summary>Saves a creature that is new, with its entity. Returns the file.</summary>
    public static string SaveNew(CreaturePrototype creature, string entityText) =>
        PrototypeFileWriter.Save(Folder, creature.ID, $"# Made with the Creature Editor.\n{string.Join('\n', Lines(creature))}\n\n{entityText}");
}

using System.Numerics;
using System.Text;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Clothing;

/// <summary>
/// Writes clothing as the workshop saves it: an entity in <c>Armor/Clothes/&lt;id&gt;.yml</c>, or the components of an entity in the file that has it. Only what
/// is different is written, from the parent if there is one and else from what a part is without being told.
/// </summary>
public static class ClothingAuthoring
{
    public const string ComponentName = "Clothing";
    public const string Folder = "Armor/Clothes";

    public static List<string> ComponentLines(in ClothingComponent clothing, in ClothingComponent? parent, int indent)
    {
        string pad = new(' ', indent), inner = pad + "  ";
        var lines = new List<string> { pad + "- type: " + ComponentName };
        if (clothing.Layer != (parent?.Layer ?? new ClothingComponent().Layer)) lines.Add($"{inner}layer: {clothing.Layer}");
        Parts("soft", clothing.Soft, parent?.Soft, inner, lines);
        Parts("hard", clothing.Hard, parent?.Hard, inner, lines);
        return lines;
    }

    private static void Parts<T>(string key, Dictionary<string, T>? parts, Dictionary<string, T>? parents, string pad, List<string> lines) where T : class, new()
    {
        var own = new List<string>();
        foreach (var (name, part) in parts ?? [])
        {
            var above = parents?.GetValueOrDefault(name);
            var fields = Differences(part, above ?? new T());
            if (fields.Count == 0 && above != null) continue;
            own.Add($"{pad}  {Quote(name)}:{(fields.Count == 0 ? " {}" : string.Empty)}");
            own.AddRange(fields.Select(f => $"{pad}    {f}"));
        }
        // A part that is gone has to be said to be off, or it would come back from the parent.
        foreach (string name in parents?.Keys ?? Enumerable.Empty<string>())
            if (parts?.ContainsKey(name) != true) own.AddRange([$"{pad}  {Quote(name)}:", $"{pad}    off: true"]);
        if (own.Count == 0) return;
        lines.Add($"{pad}{key}:");
        lines.AddRange(own);
    }

    private static List<string> Differences<T>(T part, T from) where T : class
    {
        var lines = new List<string>();
        foreach (var field in typeof(T).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            string value = Written(field.GetValue(part));
            if (value != Written(field.GetValue(from))) lines.Add($"{char.ToLowerInvariant(field.Name[0])}{field.Name[1..]}: {value}");
        }
        return lines;
    }

    private static string Written(object? value) => value switch
    {
        null => "\"\"",
        bool b => b ? "true" : "false",
        float f => F(f),
        string s => Quote(s),
        Vector3 v => V(v),
        Quaternion q => Q(q),
        Enum e => e.ToString(),
        _ => throw new NotSupportedException($"{value.GetType().Name} can't be written in clothing."),
    };

    /// <summary>A whole new entity. With a parent it has only what is different.</summary>
    public static string NewFile(string id, string? parentId, in ArmorPieceComponent piece, in ArmorPieceComponent? parentPiece, in ClothingComponent clothing, in ClothingComponent? parent)
    {
        var text = new StringBuilder("# Made in the Clothing Workshop.\n- type: entity\n  id: ").Append(id).Append('\n');
        if (!string.IsNullOrEmpty(parentId)) text.Append("  parent: ").Append(parentId).Append('\n');
        text.Append("  components:\n");
        if (string.IsNullOrEmpty(parentId)) text.Append("  - type: Transform\n");
        if (parentPiece is not { } above || !SameFit(piece, above)) Add(ArmorPieceAuthoring.ComponentLines(piece, 2));
        Add(ComponentLines(clothing, parent, 2));
        return text.ToString();

        void Add(List<string> lines)
        {
            foreach (string line in lines) text.Append(line).Append('\n');
        }
    }

    private static bool SameFit(in ArmorPieceComponent a, in ArmorPieceComponent b) => a.Name == b.Name && a.Socket == b.Socket && a.Bone == b.Bone;

    /// <summary>Saves it, and returns the path and what the file says now.</summary>
    public static string Save(string id, string? parentId, in ArmorPieceComponent piece, in ArmorPieceComponent? parentPiece, in ClothingComponent clothing, in ClothingComponent? parent,
        out string text)
    {
        var (ownPiece, ownClothing, above) = (piece, clothing, parent);
        string made = NewFile(id, parentId, piece, parentPiece, clothing, parent);
        string root = PoseAuthoring.ResolveSourcePrototypesDirectory();
        bool hasPiece = EntityComponentAuthoring.FindEntityFile(root, id) is not { } file || parentPiece is not { } abovePiece || !SameFit(piece, abovePiece) || SaysPiece(File.ReadAllText(file), id);
        if (hasPiece) EntityComponentAuthoring.Save(id, ArmorPieceAuthoring.ComponentName, indent => ArmorPieceAuthoring.ComponentLines(ownPiece, indent), Folder, () => made, out _);
        return EntityComponentAuthoring.Save(id, ComponentName, indent => ComponentLines(ownClothing, above, indent), Folder, () => made, out text);
    }

    private static bool SaysPiece(string text, string id)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        return IkConstraintAuthoring.TryFindEntity(lines, id, out var doc) && IkConstraintAuthoring.TryFindComponent(lines, doc, ArmorPieceAuthoring.ComponentName, out _);
    }
}

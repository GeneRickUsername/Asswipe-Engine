using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Craft;

/// <summary>
/// Hulls as the Hull Editor saves them: an entity in <c>Assets/Prototypes/Entities/Hulls</c> that the spawn menu and the Factory Floor
/// have like any other part. One that was made from another entity has that as its parent, so a turret still turns and holds its gun.
/// </summary>
public static class HullFiles
{
    public const string Folder = "Entities/Hulls";

    /// <summary>The entities that are hulls, sorted.</summary>
    public static List<string> All(PrototypeManager protos) =>
        [.. protos.EntityPrototypeIds.Where(id => protos.TryGetEntityPrototype(id)?.Components.ContainsKey("HullCage") == true).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>A copy of the hull of an entity, to change.</summary>
    public static HullCage? Load(PrototypeManager protos, string id)
    {
        if (protos.TryGetEntityPrototype(id) is not { } entity || !entity.Components.TryGetValue("HullCage", out var fields)
            || !protos.TryCreateComponent("HullCage", fields, id, out var made) || made is not HullCageComponent hull) return null;
        // Entities may share the one that the component has.
        return CraftDesign.ResolveHull(ref hull) is { } cage ? CraftDesign.DeserializeHull(CraftDesign.SerializeHull(cage)) : null;
    }

    /// <summary>It was made in the editor, so it may be written over.</summary>
    public static bool IsOwn(string id) => File.Exists(Path.Combine(PoseAuthoring.ResolveSourcePrototypesDirectory(), Folder, PoseAuthoring.SanitizeFileName(id) + ".yml"));

    public static string Write(string id, string? parent, HullCage cage) =>
        "# Made with the Hull Editor.\n- type: entity\n  id: " + id + "\n" + (string.IsNullOrEmpty(parent) ? "" : $"  parent: {parent}\n")
        + "  components:\n  - type: Transform\n    position: [0, 0, 0]\n  - type: HullCage\n    collide: true\n    data: '" + CraftDesign.SerializeHull(cage).Replace("'", "''") + "'\n";

    /// <summary>Saves a hull and makes it known to the running game. Returns the file.</summary>
    /// <param name="from">The entity that it was made from, or empty.</param>
    public static string Save(PrototypeManager protos, string id, string from, HullCage cage)
    {
        string? parent = string.Equals(from, id, StringComparison.OrdinalIgnoreCase) ? protos.TryGetEntityPrototype(id)?.Parent
            // A hull made from another one of the editor is a hull of its own, and doesn't change when that is deleted.
            : from.Length > 0 && IsOwn(from) ? protos.TryGetEntityPrototype(from)?.Parent : from;
        string text = Write(id, parent, cage);
        string path = PrototypeFileWriter.Save(Folder, id, text);
        protos.RegisterEntityText(text);
        return path;
    }
}

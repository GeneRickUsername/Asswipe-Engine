using Asswipe.Shared.Animation;

namespace Asswipe.Shared.YAML;

/// <summary>
/// Writes one component block of an entity prototype back into the YAML file that defines the entity, leaving the rest of
/// the file (other components, comments, other entities) as it was. Editors that author a component on an entity
/// (armor pieces, containers, LoadInventory) save through this.
/// </summary>
public static class EntityComponentAuthoring
{
    /// <summary>
    /// <paramref name="text"/> with entity <paramref name="entityId"/>'s <c>- type: <paramref name="component"/></c> block
    /// replaced by <paramref name="lines"/> (given the list indent), or appended under <c>components:</c> when the entity
    /// has none. Null lines remove the block. Returns null when the entity is not in the text.
    /// </summary>
    public static string? Patch(string text, string entityId, string component, Func<int, List<string>>? lines)
    {
        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        bool trailing = text.EndsWith('\n');
        var all = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (trailing) all.RemoveAt(all.Count - 1);
        if (!IkConstraintAuthoring.TryFindEntity(all, entityId, out var doc)) return null;

        if (IkConstraintAuthoring.TryFindComponent(all, doc, component, out var block))
        {
            int indent = all[block.Start].Length - all[block.Start].TrimStart().Length;
            all.RemoveRange(block.Start, block.End - block.Start);
            if (lines != null) all.InsertRange(block.Start, lines(indent));
        }
        else if (lines != null)
        {
            // After the entity's last non-blank line; under "components:" (adding that key when the entity has none).
            int compKey = -1;
            for (int i = doc.Start; i < doc.End && i < all.Count; i++)
                if (all[i].TrimEnd() == "  components:" || all[i].StartsWith("  components:", StringComparison.Ordinal)) { compKey = i; break; }
            int last = doc.Start;
            for (int i = doc.Start; i < doc.End && i < all.Count; i++)
                if (all[i].Trim().Length > 0 && !all[i].TrimStart().StartsWith('#')) last = i;
            var add = new List<string>();
            if (compKey < 0) add.Add("  components:");
            else if (all[compKey].TrimEnd().EndsWith("[]")) all[compKey] = "  components:";
            add.AddRange(lines(2));
            all.InsertRange(last + 1, add);
        }

        string result = string.Join(newline, all);
        return trailing ? result + newline : result;
    }

    /// <summary>
    /// Patches the component into the file defining <paramref name="entityId"/> (source tree, and the runtime copy when that
    /// is a different folder), or writes <paramref name="newFile"/>() to <c>&lt;newFolder&gt;/&lt;id&gt;.yml</c> when no
    /// file defines it. Returns the source path; <paramref name="text"/> is what was written there.
    /// </summary>
    public static string Save(string entityId, string component, Func<int, List<string>>? lines, string newFolder, Func<string> newFile, out string text)
    {
        if (!PrototypeFileWriter.IsValidId(entityId)) throw new ArgumentException($"'{entityId}' is not a valid id.");
        string root = PoseAuthoring.ResolveSourcePrototypesDirectory();
        string? path = FindEntityFile(root, entityId);
        if (path == null)
        {
            text = newFile();
            return PrototypeFileWriter.Save(newFolder, entityId, text);
        }

        text = Patch(File.ReadAllText(path), entityId, component, lines) ?? throw new InvalidOperationException($"'{entityId}' was not found in {path}.");
        File.WriteAllText(path, text);
        string runtimeRoot = Path.GetFullPath(Path.Combine("Assets", "Prototypes"));
        if (Directory.Exists(runtimeRoot) && !string.Equals(Path.GetFullPath(root), runtimeRoot, StringComparison.Ordinal))
        {
            string runtimePath = Path.Combine(runtimeRoot, Path.GetRelativePath(root, path));
            if (File.Exists(runtimePath) && Patch(File.ReadAllText(runtimePath), entityId, component, lines) is { } rt) File.WriteAllText(runtimePath, rt);
        }
        return path;
    }

    /// <summary>The YAML file under <paramref name="root"/> that defines entity <paramref name="entityId"/>, or null.</summary>
    public static string? FindEntityFile(string root, string entityId)
    {
        if (!Directory.Exists(root)) return null;
        foreach (var f in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
        {
            if (!f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)) continue;
            if (IkConstraintAuthoring.TryFindEntity(File.ReadAllLines(f), entityId, out _)) return f;
        }
        return null;
    }
}

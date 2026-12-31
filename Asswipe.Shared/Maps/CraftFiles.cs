using Asswipe.Shared.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Maps;

/// <summary>
/// Dedicated folder for saved Craft / Vehicle / Ship / Console / Station Blueprint Maps (<c>Assets/Crafts/*.yml</c>).
/// Saved in Format-3 <see cref="MapDocument"/> YAML (so full <c>BlockLayout</c>, <c>PipeLayout</c>, <c>Ship</c>, and
/// live-wired <c>Board</c> components survive intact), while staying completely separate from playable world maps in
/// <c>Assets/Maps</c> and strictly leaf-only (no nested <c>LevelStamp</c> or <c>MapSpace</c> chains).
/// </summary>
public static class CraftFiles
{
    public const string RuntimeDirectory = "Assets/Crafts";

    public static string EnsureDirectory(string directory = RuntimeDirectory)
    {
        string full = Path.GetFullPath(directory);
        try { Directory.CreateDirectory(full); }
        catch { /* read-only install */ }
        return full;
    }

    /// <summary>Lists every craft/vehicle blueprint map in <c>Assets/Crafts</c>, sorted by file name.</summary>
    public static List<MapFiles.Entry> List(string directory = RuntimeDirectory)
    {
        string full = EnsureDirectory(directory);
        var list = new List<MapFiles.Entry>();
        if (!Directory.Exists(full)) return list;
        foreach (string path in Directory.EnumerateFiles(full)
                     .Where(f => f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
        {
            var (name, format, objects, players, error) = MapSerializer.Summarize(path);
            list.Add(new MapFiles.Entry(Path.GetFileName(path), path, name, format, objects, players, error));
        }
        return list;
    }

    /// <summary>Resolves a craft map by id or path inside <c>Assets/Crafts</c>; null if not found.</summary>
    public static string? Resolve(string idOrPath, string directory = RuntimeDirectory)
    {
        if (string.IsNullOrWhiteSpace(idOrPath)) return null;
        if (File.Exists(idOrPath)) return Path.GetFullPath(idOrPath);
        string full = EnsureDirectory(directory);
        foreach (string ext in new[] { "", ".yml", ".yaml" })
        {
            string candidate = Path.Combine(full, idOrPath + ext);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static string SourceDirectory()
    {
        string prototypes = PoseAuthoring.ResolveSourcePrototypesDirectory();
        return Path.GetFullPath(Path.Combine(prototypes, "..", "Crafts"));
    }

    /// <summary>
    /// Validates that <paramref name="doc"/> has no map/craft dependency chains (leaf-only), then writes
    /// <c>&lt;id&gt;.yml</c> to both runtime and source <c>Assets/Crafts</c>.
    /// </summary>
    public static bool TrySave(string id, MapDocument doc, PrototypeManager? prototypes, out string savedPath, out string error)
    {
        savedPath = string.Empty;
        if (!MapDependencyGuard.ValidateCraft(id, doc, prototypes, out error)) return false;

        string fileName = PoseAuthoring.SanitizeFileName(id);
        if (fileName.Length == 0)
        {
            error = $"Craft id '{id}' has no usable file name characters.";
            return false;
        }

        string yaml = MapSerializer.Write(doc);
        string runtime = EnsureDirectory();
        savedPath = Path.Combine(runtime, fileName + ".yml");
        File.WriteAllText(savedPath, yaml);

        string source = SourceDirectory();
        if (!string.Equals(source, runtime, StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.GetDirectoryName(source)))
        {
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, fileName + ".yml"), yaml);
        }
        return true;
    }
}

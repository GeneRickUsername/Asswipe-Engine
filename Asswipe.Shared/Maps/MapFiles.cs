using Asswipe.Shared.Animation;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Maps;

/// <summary>
/// The map folder: <c>Assets/Maps</c> next to the executable (what the game loads), plus the source tree's copy that the Map
/// Editor also writes to so saved maps survive a rebuild (same scheme as <see cref="YAML.PrototypeFileWriter"/>).
/// A missing folder is created; unreadable files are listed with their error instead of breaking the list.
/// </summary>
public static class MapFiles
{
    public const string RuntimeDirectory = "Assets/Maps";
    public const string ModulesDirectory = "Assets/Maps/Modules";

    public sealed record Entry(string FileName, string Path, string Name, int Format, int Objects, int PlayerSpawns, string Error)
    {
        public string Id => System.IO.Path.GetFileNameWithoutExtension(FileName);
        public bool Valid => Error.Length == 0;
    }

    /// <summary>Full path of the runtime map folder, created if missing.</summary>
    public static string EnsureDirectory(string directory = RuntimeDirectory)
    {
        string full = Path.GetFullPath(directory);
        try { Directory.CreateDirectory(full); }
        catch { /* read-only install: list stays empty */ }
        return full;
    }

    /// <summary>Every .yml/.yaml in the folder (not recursive), sorted by file name. Includes mounted game overlays when using the default map directory.</summary>
    public static List<Entry> List(string directory = RuntimeDirectory)
    {
        var byId = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        var dirs = string.Equals(directory, RuntimeDirectory, StringComparison.OrdinalIgnoreCase) && AssetPaths.Overlays.Count > 0
            ? AssetPaths.EnumerateDirectories(directory)
            : new List<string> { EnsureDirectory(directory) };

        foreach (string full in dirs)
        {
            if (!Directory.Exists(full)) continue;
            foreach (string path in Directory.EnumerateFiles(full)
                         .Where(f => f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
            {
                var (name, format, objects, players, error) = MapSerializer.Summarize(path);
                var entry = new Entry(Path.GetFileName(path), path, name, format, objects, players, error);
                byId[entry.Id] = entry;
            }
        }
        return byId.Values.OrderBy(e => e.FileName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Playable world maps plus stampable level modules in <c>Assets/Maps/Modules</c> (never crafts).</summary>
    public static List<Entry> ListLevels(string directory = RuntimeDirectory)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<Entry>();
        foreach (var e in List(directory))
            if (seen.Add(e.Id)) list.Add(e);
        if (string.Equals(directory, RuntimeDirectory, StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.GetFullPath(ModulesDirectory)))
        {
            foreach (var e in List(ModulesDirectory))
                if (seen.Add(e.Id)) list.Add(e);
        }
        list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FileName, b.FileName));
        return list;
    }

    /// <summary>Everything that can be stamped into a map: level modules, orbital/surface craft blueprints (Station, Ring, Dock, ...), and maps.</summary>
    public static List<Entry> ListStampables(string directory = RuntimeDirectory)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<Entry>();
        foreach (var e in ListLevels(directory))
            if (seen.Add(e.Id)) list.Add(e);
        if (string.Equals(directory, RuntimeDirectory, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var c in CraftFiles.List())
                if (seen.Add(c.Id)) list.Add(c);
        }
        list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FileName, b.FileName));
        return list;
    }

    /// <summary>Path of a playable world map in <c>Assets/Maps</c> (checking game overlays first, then base engine).</summary>
    public static string? ResolvePlayable(string idOrPath, string directory = RuntimeDirectory)
    {
        if (string.IsNullOrWhiteSpace(idOrPath)) return null;
        var dirs = string.Equals(directory, RuntimeDirectory, StringComparison.OrdinalIgnoreCase) && AssetPaths.Overlays.Count > 0
            ? AssetPaths.EnumerateDirectories(directory)
            : new List<string> { EnsureDirectory(directory) };

        for (int i = dirs.Count - 1; i >= 0; i--)
        {
            string full = dirs[i];
            foreach (string ext in new[] { "", ".yml", ".yaml" })
            {
                string candidate = Path.Combine(full, idOrPath + ext);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    /// <summary>Path of a map by id (file name without extension) or file name; checks playable Maps, then Modules, then Craft blueprints.</summary>
    public static string? Resolve(string idOrPath, string directory = RuntimeDirectory)
    {
        if (string.IsNullOrWhiteSpace(idOrPath)) return null;
        if (File.Exists(idOrPath)) return Path.GetFullPath(idOrPath);
        if (ResolvePlayable(idOrPath, directory) is { } playable) return playable;
        if (string.Equals(directory, RuntimeDirectory, StringComparison.OrdinalIgnoreCase))
        {
            string modules = Path.GetFullPath(ModulesDirectory);
            if (Directory.Exists(modules))
            {
                foreach (string ext in new[] { "", ".yml", ".yaml" })
                {
                    string candidate = Path.Combine(modules, idOrPath + ext);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return CraftFiles.Resolve(idOrPath);
        }
        return null;
    }

    public static string SourceDirectory()
    {
        string prototypes = PoseAuthoring.ResolveSourcePrototypesDirectory();
        return Path.GetFullPath(Path.Combine(prototypes, "..", "Maps"));
    }

    /// <summary>Writes <c>&lt;id&gt;.yml</c> to the source tree and the runtime folder. Returns the runtime path.</summary>
    public static string Save(string id, MapDocument doc)
    {
        string fileName = PoseAuthoring.SanitizeFileName(id);
        if (fileName.Length == 0) throw new ArgumentException($"Map id '{id}' has no usable file name characters.");
        string yaml = MapSerializer.Write(doc);

        string runtime = EnsureDirectory();
        string runtimePath = Path.Combine(runtime, fileName + ".yml");
        File.WriteAllText(runtimePath, yaml);

        string source = SourceDirectory();
        if (!string.Equals(source, runtime, StringComparison.Ordinal) && Directory.Exists(Path.GetDirectoryName(source)))
        {
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, fileName + ".yml"), yaml);
        }
        return runtimePath;
    }
}

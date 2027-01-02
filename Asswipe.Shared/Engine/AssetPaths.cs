namespace Asswipe.Shared.Engine;

/// <summary>
/// Layered asset resolver (base engine <c>Assets/</c> plus zero or more game/mod overlay <c>Assets/</c> folders).
/// Single-file lookups (<see cref="Resolve"/>) search overlays top-down so a game overrides base engine files without
/// mutating the engine tree. Directory enumerations (<see cref="EnumerateDirectories"/>) return base first, then
/// overlays in registration order so YAML prototypes and patches layer deterministically.
/// </summary>
public static class AssetPaths
{
    private static readonly object Gate = new();
    private static readonly List<string> OverlayRoots = new();

    /// <summary>Primary engine assets root (defaults to <c>Assets</c> relative to current working directory).</summary>
    public static string BaseRoot { get; set; } = "Assets";

    /// <summary>Currently mounted overlay asset roots (e.g. <c>../TheSecretOfTheIsland/Assets</c>), in load order.</summary>
    public static IReadOnlyList<string> Overlays
    {
        get { lock (Gate) return OverlayRoots.ToArray(); }
    }

    /// <summary>Mounts an overlay <c>Assets</c> directory on top of the engine base assets.</summary>
    public static void MountOverlay(string assetsDirectory)
    {
        if (string.IsNullOrWhiteSpace(assetsDirectory)) return;
        string full = Path.GetFullPath(assetsDirectory);
        lock (Gate)
        {
            if (!OverlayRoots.Any(r => string.Equals(r, full, StringComparison.OrdinalIgnoreCase)))
                OverlayRoots.Add(full);
        }
    }

    /// <summary>Removes all mounted overlays (useful in unit tests).</summary>
    public static void ClearOverlays()
    {
        lock (Gate) OverlayRoots.Clear();
    }

    /// <summary>
    /// Resolves a relative <c>Assets/...</c> path (or bare subpath) against mounted overlays first (top-down),
    /// then the base <see cref="BaseRoot"/>, falling back to <paramref name="path"/> unchanged.
    /// </summary>
    public static string Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        if (Path.IsPathRooted(path)) return path;

        string? rel = StripAssetsPrefix(path);
        if (rel != null)
        {
            string[] overlays;
            lock (Gate) overlays = OverlayRoots.ToArray();
            for (int i = overlays.Length - 1; i >= 0; i--)
            {
                string candidate = Path.Combine(overlays[i], rel);
                if (File.Exists(candidate) || Directory.Exists(candidate))
                    return candidate;
            }

            string baseCandidate = Path.Combine(Path.GetFullPath(BaseRoot), rel);
            if (File.Exists(baseCandidate) || Directory.Exists(baseCandidate))
                return baseCandidate;
        }

        return path;
    }

    /// <summary>
    /// Returns every existing directory matching <paramref name="assetsSubPath"/> (e.g. <c>"Assets/Prototypes"</c> or
    /// <c>"Prototypes"</c>) in load order: base engine first, then mounted overlays in registration order.
    /// </summary>
    public static List<string> EnumerateDirectories(string assetsSubPath)
    {
        var dirs = new List<string>();
        string rel = StripAssetsPrefix(assetsSubPath) ?? assetsSubPath.TrimStart('/', '\\');

        string baseDir = string.IsNullOrEmpty(rel)
            ? Path.GetFullPath(BaseRoot)
            : Path.Combine(Path.GetFullPath(BaseRoot), rel);
        if (Directory.Exists(baseDir))
            dirs.Add(baseDir);

        string[] overlays;
        lock (Gate) overlays = OverlayRoots.ToArray();
        foreach (string root in overlays)
        {
            string dir = string.IsNullOrEmpty(rel) ? root : Path.Combine(root, rel);
            if (Directory.Exists(dir) && !dirs.Any(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase)))
                dirs.Add(dir);
        }

        return dirs;
    }

    /// <summary>
    /// Enumerates files across base + overlays for <paramref name="assetsSubPath"/>. When an overlay supplies the same
    /// relative file path as a lower layer, the overlay file shadows the lower one.
    /// </summary>
    public static List<(string RelativePath, string FullPath)> EnumerateFilesLayered(
        string assetsSubPath,
        SearchOption option = SearchOption.AllDirectories,
        Func<string, bool>? filter = null)
    {
        var byRel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in EnumerateDirectories(assetsSubPath))
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*", option))
            {
                if (filter != null && !filter(file)) continue;
                string rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
                byRel[rel] = file;
            }
        }

        return byRel
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
    }

    public static string? StripAssetsPrefix(string path)
    {
        string norm = path.Replace('\\', '/').TrimStart('/');
        if (norm.Equals("Assets", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        if (norm.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            return norm["Assets/".Length..];
        return null;
    }
}

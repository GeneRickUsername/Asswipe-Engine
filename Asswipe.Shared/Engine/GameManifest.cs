using System.Reflection;
using System.Runtime.Loader;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Shared.Engine;

/// <summary>
/// Describes a standalone game layered on top of Asswipe Engine (loaded from <c>game.yml</c> inside the game folder).
/// Configures overlay assets, optional game-specific C# assembly loading, entry map, and release baking rules.
/// </summary>
public sealed class GameManifest
{
    public string Name { get; set; } = "AsswipeGame";
    public string Title { get; set; } = "Asswipe Engine";
    /// <summary>Relative path inside the game folder to its overlay Assets directory (default <c>Assets</c>).</summary>
    public string AssetsDir { get; set; } = "Assets";
    /// <summary>Optional relative path to a compiled game C# assembly (.dll) loaded before systems &amp; prototypes register.</summary>
    public string? Assembly { get; set; }
    /// <summary>Optional map id launched automatically when starting the game (e.g. <c>RedactedBay</c>).</summary>
    public string? EntryMap { get; set; }
    /// <summary>Maps included when baking a standalone release build.</summary>
    public List<string> Maps { get; set; } = new();
    /// <summary>Extra entity or data prototype IDs retained by the baker even if spawned dynamically (RunSeed items, enemies, etc.).</summary>
    public List<string> ExtraPrototypes { get; set; } = new();
    /// <summary>Extra relative asset paths or glob prefixes (e.g. <c>Assets/Dialogue/</c>) always copied by the baker.</summary>
    public List<string> KeepPaths { get; set; } = new();
    /// <summary>When true, the release baker omits procedurally regenerated textures (ground layers, trim sheets, SPOM/impostor caches).</summary>
    public bool SkipGeneratedTextures { get; set; } = true;
    /// <summary>When true, the release baker omits authoring/dev-only files (.step, .blend, .FCStd, .py, editor suites, unused crafts).</summary>
    public bool StripDevTools { get; set; } = true;

    /// <summary>Resolved absolute directory containing <c>game.yml</c>.</summary>
    [YamlIgnore] public string GameDirectory { get; set; } = string.Empty;

    /// <summary>Active game manifest for the current process, or null when running the bare engine.</summary>
    public static GameManifest? Active { get; private set; }

    public static GameManifest Load(string pathOrDirectory)
    {
        string full = Path.GetFullPath(pathOrDirectory);
        string manifestPath = Directory.Exists(full) ? Path.Combine(full, "game.yml") : full;
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException($"Game manifest not found: '{manifestPath}'");

        string dir = Path.GetDirectoryName(manifestPath)!;
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        var manifest = deserializer.Deserialize<GameManifest>(File.ReadAllText(manifestPath)) ?? new GameManifest();
        manifest.GameDirectory = dir;
        return manifest;
    }

    /// <summary>
    /// Mounts this game's overlay <c>Assets/</c> directory and loads its optional C# assembly so
    /// <see cref="SystemRegistry"/> and <see cref="YAML.PrototypeManager"/> automatically discover all game code.
    /// </summary>
    public void Activate()
    {
        Active = this;

        string overlayAssets = Path.IsPathRooted(AssetsDir)
            ? AssetsDir
            : Path.GetFullPath(Path.Combine(GameDirectory, AssetsDir));
        if (Directory.Exists(overlayAssets))
            AssetPaths.MountOverlay(overlayAssets);

        if (!string.IsNullOrWhiteSpace(Assembly))
        {
            string dllPath = Path.IsPathRooted(Assembly)
                ? Assembly
                : Path.GetFullPath(Path.Combine(GameDirectory, Assembly));
            if (File.Exists(dllPath))
            {
                bool alreadyLoaded = AppDomain.CurrentDomain.GetAssemblies()
                    .Any(a => !a.IsDynamic && string.Equals(a.Location, dllPath, StringComparison.OrdinalIgnoreCase));
                if (!alreadyLoaded)
                    AssemblyLoadContext.Default.LoadFromAssemblyPath(dllPath);
            }
            else
            {
                Console.WriteLine($"[GameManifest] Warning: game assembly not found at '{dllPath}'.");
            }
        }
    }

    public static void ResetActive()
    {
        Active = null;
        AssetPaths.ClearOverlays();
    }
}

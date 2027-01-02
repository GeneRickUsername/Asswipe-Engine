using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using YamlDotNet.RepresentationModel;

namespace Asswipe.Shared.Engine;

public sealed class BakeOptions
{
    public GameManifest? Manifest { get; set; }
    /// <summary>Selected map IDs to ship (e.g. ["RedactedBay"]). Combined with <see cref="GameManifest.Maps"/>.</summary>
    public List<string> Maps { get; set; } = new();
    /// <summary>Extra entity or data prototype IDs to keep even if spawned dynamically at runtime.</summary>
    public List<string> ExtraPrototypes { get; set; } = new();
    /// <summary>Extra relative asset prefixes under Assets/ to copy unconditionally (e.g. "Dialogue/").</summary>
    public List<string> KeepPaths { get; set; } = new();
    /// <summary>Skip procedurally regenerated texture folders (Ground, Trims, Generated, SPOM/impostor caches).</summary>
    public bool SkipGeneratedTextures { get; set; } = true;
    /// <summary>Strip authoring &amp; dev-only files (.step, .blend, .FCStd, .py, AnimCaptureSuites).</summary>
    public bool StripDevTools { get; set; } = true;
    /// <summary>Optional extra compiled .NET assemblies (.dll) to scan for hardcoded prototype IDs and asset paths.</summary>
    public List<string> BinaryPathsToScan { get; set; } = new();
    /// <summary>When true, automatically scans the game's compiled assembly (<see cref="GameManifest.Assembly"/>) for hardcoded prototype IDs and asset paths.</summary>
    public bool ScanGameBinaryStrings { get; set; } = true;
    /// <summary>Destination directory where baked <c>Assets/</c> will be written.</summary>
    public required string OutputDirectory { get; set; }
    /// <summary>Optional path to create a SmallestSize compressed <c>.zip</c> archive of <see cref="OutputDirectory"/>.</summary>
    public string? ZipOutputPath { get; set; }
}

public sealed record BakeReport(
    int MapsCopied,
    int PrototypeFilesWritten,
    int PrototypeDocsKept,
    int PrototypeDocsStripped,
    int AssetFilesCopied,
    int GeneratedTextureFilesSkipped,
    int DevFilesSkipped,
    long TotalBytesWritten,
    long SkippedGeneratedBytes);

/// <summary>
/// Tree-shaking release packager for shipping standalone games built on Asswipe Engine.
/// Walks selected maps + extra prototypes + core runtime essentials, resolves base + game overlay assets,
/// strips unreferenced models/maps/prototypes and deleted tombstones, and optionally omits procedurally
/// generated textures (<c>--skip-generated-textures</c>) that the engine regenerates &amp; caches on first launch.
/// </summary>
public static class ReleaseBaker
{
    private static readonly Regex AssetPathRegex = new(
        @"Assets[/\\][A-Za-z0-9_\-./\\ ]+\.[A-Za-z0-9]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> DevAuthoringExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".step", ".stp", ".fcstd", ".fcstd1", ".blend", ".blend1", ".py", ".pyc", ".psd", ".xcf"
    };

    private static readonly string[] GeneratedTexturePrefixes =
    {
        "Textures/Ground/",
        "Textures/Trims/",
        "Textures/Generated/",
        "Cache/"
    };

    private static readonly string[] CoreRequiredPrototypePrefixes =
    {
        "UI/",
        "Shaders/",
        "Audio/",
        "Body/",
        "Animation/",
        "Atmosphere/",
        "Surface/"
    };

    public static bool IsGeneratedTexturePath(string relativeToAssets)
    {
        string norm = relativeToAssets.Replace('\\', '/').TrimStart('/');
        foreach (string pref in GeneratedTexturePrefixes)
            if (norm.StartsWith(pref, StringComparison.OrdinalIgnoreCase)) return true;

        string file = Path.GetFileName(norm);
        if (file.EndsWith(".spom", StringComparison.OrdinalIgnoreCase)) return true;
        if (norm.StartsWith("Textures/", StringComparison.OrdinalIgnoreCase) &&
            file.Contains("impostor", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    public static bool IsDevAuthoringPath(string relativeToAssets)
    {
        string norm = relativeToAssets.Replace('\\', '/').TrimStart('/');
        if (norm.Contains("/parts_step/", StringComparison.OrdinalIgnoreCase) ||
            norm.Contains("/__pycache__/", StringComparison.OrdinalIgnoreCase))
            return true;
        string ext = Path.GetExtension(norm);
        if (DevAuthoringExtensions.Contains(ext)) return true;
        string file = Path.GetFileName(norm);
        if (file.Equals("AnimCaptureSuites.yml", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static BakeReport Bake(BakeOptions options)
    {
        if (options.Manifest != null)
            options.Manifest.Activate();

        var selectedMaps = new HashSet<string>(options.Maps, StringComparer.OrdinalIgnoreCase);
        string? gameMapsDir = null;
        if (options.Manifest != null)
        {
            if (!string.IsNullOrWhiteSpace(options.Manifest.EntryMap)) selectedMaps.Add(options.Manifest.EntryMap);
            foreach (var m in options.Manifest.Maps) if (!string.IsNullOrWhiteSpace(m)) selectedMaps.Add(m);

            string overlayAssets = Path.IsPathRooted(options.Manifest.AssetsDir)
                ? options.Manifest.AssetsDir
                : Path.GetFullPath(Path.Combine(options.Manifest.GameDirectory, options.Manifest.AssetsDir));
            string candidateMapsDir = Path.Combine(overlayAssets, "Maps");
            if (Directory.Exists(candidateMapsDir))
            {
                gameMapsDir = candidateMapsDir;
                // Auto-include maps authored inside the game's own Assets/Maps/ (never base engine default maps!)
                if (selectedMaps.Count == 0)
                {
                    foreach (string mf in Directory.EnumerateFiles(candidateMapsDir, "*.*")
                                 .Where(f => f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)))
                        selectedMaps.Add(Path.GetFileNameWithoutExtension(mf));
                }
            }
        }

        var extraProtos = new HashSet<string>(options.ExtraPrototypes, StringComparer.OrdinalIgnoreCase);
        if (options.Manifest != null)
            foreach (var p in options.Manifest.ExtraPrototypes) if (!string.IsNullOrWhiteSpace(p)) extraProtos.Add(p);

        var keepPrefixes = new List<string>(options.KeepPaths);
        if (options.Manifest != null) keepPrefixes.AddRange(options.Manifest.KeepPaths);
        // Always retain Shaders, Fonts, and Dialogue spreadsheets
        keepPrefixes.Add("Shaders/");
        keepPrefixes.Add("Fonts/");
        keepPrefixes.Add("Dialogue/");

        bool skipGenTex = options.SkipGeneratedTextures && (options.Manifest?.SkipGeneratedTextures ?? true);
        bool stripDev = options.StripDevTools && (options.Manifest?.StripDevTools ?? true);

        // 1. Load resolved Base + Game prototypes in an isolated Core world so all patches & deletions apply cleanly
        using var world = World.Create();
        var compReg = new ComponentRegistry();
        var proto = new PrototypeManager(world, compReg);
        proto.LoadPrototypesFromDirectories(AssetPaths.EnumerateDirectories("Assets/Prototypes"));

        // Build lookup of all live prototype IDs (entity + data) for reachability tracing
        var knownIds = new HashSet<string>(proto.EntityPrototypeIds, StringComparer.OrdinalIgnoreCase);
        foreach (var dict in proto.RawDataPrototypes.Values)
            foreach (var id in dict.Keys) knownIds.Add(id);

        var reachableIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reachableAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();

        void EnqueueId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            if (!knownIds.Contains(id)) return;
            if (reachableIds.Add(id)) queue.Enqueue(id);
        }

        void ScanTextForRefs(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (Match m in AssetPathRegex.Matches(text))
            {
                string? rel = AssetPaths.StripAssetsPrefix(m.Value.Trim());
                if (!string.IsNullOrEmpty(rel)) reachableAssets.Add(rel);
            }
            if (knownIds.Contains(text.Trim()))
                EnqueueId(text.Trim());
        }

        // 2. Seed reachability from selected maps
        string outAssets = Path.Combine(Path.GetFullPath(options.OutputDirectory), "Assets");
        Directory.CreateDirectory(outAssets);

        int mapsCopied = 0;
        long totalBytes = 0;

        foreach (string mapId in selectedMaps)
        {
            // Prefer maps inside the game's own Assets/Maps folder; fall back to MapFiles only if explicitly named.
            string? mapPath = null;
            if (gameMapsDir != null)
            {
                foreach (string ext in new[] { "", ".yml", ".yaml" })
                {
                    string c = Path.Combine(gameMapsDir, mapId + ext);
                    if (File.Exists(c)) { mapPath = c; break; }
                }
            }
            if (mapPath == null && options.Maps.Contains(mapId, StringComparer.OrdinalIgnoreCase))
                mapPath = MapFiles.ResolvePlayable(mapId) ?? MapFiles.Resolve(mapId);

            if (mapPath == null || !File.Exists(mapPath)) continue;

            string content = File.ReadAllText(mapPath);
            ScanMapYaml(content, EnqueueId, ScanTextForRefs);

            string destMap = Path.Combine(outAssets, "Maps", Path.GetFileName(mapPath));
            Directory.CreateDirectory(Path.GetDirectoryName(destMap)!);
            File.Copy(mapPath, destMap, overwrite: true);
            totalBytes += new FileInfo(destMap).Length;
            mapsCopied++;
        }

        // 2b. Scan game C# binary (#US string-literal heap) so any prototype ID or Assets/... path hardcoded in C# cascades automatically!
        var binariesToScan = new List<string>(options.BinaryPathsToScan);
        if (options.ScanGameBinaryStrings && options.Manifest != null && !string.IsNullOrWhiteSpace(options.Manifest.Assembly))
        {
            string dllPath = Path.IsPathRooted(options.Manifest.Assembly)
                ? options.Manifest.Assembly
                : Path.GetFullPath(Path.Combine(options.Manifest.GameDirectory, options.Manifest.Assembly));
            if (File.Exists(dllPath)) binariesToScan.Add(dllPath);
        }
        foreach (string dll in binariesToScan.Distinct(StringComparer.OrdinalIgnoreCase))
            ScanAssemblyUserStrings(dll, EnqueueId, ScanTextForRefs);

        // 2c. Scan game's own Dialogue tables (.csv/.tsv) for referenced NPCs, items (GIVE_ITEM:X / has=X), and asset paths
        if (options.Manifest != null)
        {
            string overlayAssets = Path.IsPathRooted(options.Manifest.AssetsDir)
                ? options.Manifest.AssetsDir
                : Path.GetFullPath(Path.Combine(options.Manifest.GameDirectory, options.Manifest.AssetsDir));
            string dlgDir = Path.Combine(overlayAssets, "Dialogue");
            if (Directory.Exists(dlgDir))
            {
                foreach (string df in Directory.EnumerateFiles(dlgDir, "*.*", SearchOption.AllDirectories)
                             .Where(f => f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase)))
                {
                    ScanDialogueTokens(File.ReadAllText(df), EnqueueId, ScanTextForRefs);
                }
            }
        }

        // 3. Seed reachability from extraPrototypes + always-required engine defaults
        foreach (string id in extraProtos) EnqueueId(id);
        EnqueueId("PlayerEntity");
        EnqueueId("HumanBody");
        EnqueueId("Default");

        // Also seed all prototype IDs defined inside CoreRequiredPrototypePrefixes (UI, Shaders, Audio, Body, Animation)
        var layeredProtoFiles = AssetPaths.EnumerateFilesLayered(
            "Assets/Prototypes",
            SearchOption.AllDirectories,
            f => f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase));

        foreach (var (rel, full) in layeredProtoFiles)
        {
            bool isCore = CoreRequiredPrototypePrefixes.Any(p => rel.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            if (!isCore) continue;
            if (stripDev && IsDevAuthoringPath("Prototypes/" + rel)) continue;

            foreach (string id in ExtractDocIds(File.ReadAllText(full)))
                EnqueueId(id);
        }

        // 4. BFS walk over EntityPrototypes & DataPrototypes to find every transitively referenced prototype & asset file
        while (queue.Count > 0)
        {
            string id = queue.Dequeue();

            if (proto.TryGetEntityPrototype(id) is { } ep)
            {
                foreach (string parent in ep.EffectiveParents()) EnqueueId(parent);
                foreach (var compDict in ep.Components.Values)
                    WalkObject(compDict, ScanTextForRefs);
            }

            foreach (var rawDict in proto.RawDataPrototypes.Values)
            {
                if (rawDict.TryGetValue(id, out var rawDoc))
                    WalkObject(rawDoc, ScanTextForRefs);
            }
        }

        // 5. Write filtered prototype files (keeping only reachable, non-deleted document blocks!)
        int protoFilesWritten = 0;
        int docsKept = 0;
        int docsStripped = 0;
        int devSkipped = 0;

        // Walk base + overlay prototype directories in order so game patches/partials remain intact after base docs
        var protoDirs = AssetPaths.EnumerateDirectories("Assets/Prototypes");
        for (int dirIdx = 0; dirIdx < protoDirs.Count; dirIdx++)
        {
            string dir = protoDirs[dirIdx];
            string layerPrefix = dirIdx == 0 ? string.Empty : $"_overlay{dirIdx}/";
            foreach (string file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
                if (stripDev && IsDevAuthoringPath("Prototypes/" + rel))
                {
                    devSkipped++;
                    continue;
                }

                string yaml = File.ReadAllText(file);
                var (filteredYaml, kept, stripped) = FilterYamlFile(yaml, reachableIds, proto.DeletedEntityIds);
                docsKept += kept;
                docsStripped += stripped;
                if (kept == 0) continue;

                string dest = Path.Combine(outAssets, "Prototypes", layerPrefix + rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.WriteAllText(dest, filteredYaml);
                totalBytes += new FileInfo(dest).Length;
                protoFilesWritten++;
            }
        }

        // 6. Collect explicitly kept directories (Shaders/, Fonts/, Dialogue/, custom KeepPaths)
        foreach (string rawKeep in keepPrefixes)
        {
            string norm = (AssetPaths.StripAssetsPrefix(rawKeep) ?? rawKeep).Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(norm)) continue;

            if (norm.EndsWith('/'))
            {
                string sub = norm.TrimEnd('/');
                foreach (var (rel, _) in AssetPaths.EnumerateFilesLayered("Assets/" + sub))
                    reachableAssets.Add(sub + "/" + rel);
            }
            else
            {
                reachableAssets.Add(norm);
            }
        }

        // 7. Copy reachable asset files (skipping generated textures and dev authoring files!)
        int assetsCopied = 0;
        int genSkipped = 0;
        long genSkippedBytes = 0;

        foreach (string relAsset in reachableAssets.OrderBy(a => a, StringComparer.OrdinalIgnoreCase))
        {
            string norm = relAsset.Replace('\\', '/').TrimStart('/');
            if (norm.StartsWith("Maps/", StringComparison.OrdinalIgnoreCase) ||
                norm.StartsWith("Prototypes/", StringComparison.OrdinalIgnoreCase))
                continue; // handled above

            string resolved = AssetPaths.Resolve("Assets/" + norm);
            if (!File.Exists(resolved)) continue;

            if (stripDev && IsDevAuthoringPath(norm))
            {
                devSkipped++;
                continue;
            }

            if (skipGenTex && IsGeneratedTexturePath(norm))
            {
                genSkipped++;
                genSkippedBytes += new FileInfo(resolved).Length;
                continue;
            }

            string dest = Path.Combine(outAssets, norm);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(resolved, dest, overwrite: true);
            totalBytes += new FileInfo(dest).Length;
            assetsCopied++;
        }

        if (!string.IsNullOrWhiteSpace(options.ZipOutputPath))
            CompressDirectory(options.OutputDirectory, options.ZipOutputPath);

        return new BakeReport(
            MapsCopied: mapsCopied,
            PrototypeFilesWritten: protoFilesWritten,
            PrototypeDocsKept: docsKept,
            PrototypeDocsStripped: docsStripped,
            AssetFilesCopied: assetsCopied,
            GeneratedTextureFilesSkipped: genSkipped,
            DevFilesSkipped: devSkipped,
            TotalBytesWritten: totalBytes,
            SkippedGeneratedBytes: genSkippedBytes);
    }

    /// <summary>Compresses <paramref name="sourceDirectory"/> into a SmallestSize <c>.zip</c> archive.</summary>
    public static long CompressDirectory(string sourceDirectory, string zipOutputPath)
    {
        string fullSrc = Path.GetFullPath(sourceDirectory);
        string fullZip = Path.GetFullPath(zipOutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullZip)!);
        if (File.Exists(fullZip)) File.Delete(fullZip);
        ZipFile.CreateFromDirectory(fullSrc, fullZip, CompressionLevel.SmallestSize, includeBaseDirectory: false);
        return new FileInfo(fullZip).Length;
    }

    private static void ScanAssemblyUserStrings(string assemblyPath, Action<string> enqueueId, Action<string> scanText)
    {
        if (!File.Exists(assemblyPath)) return;
        try
        {
            using var fs = File.OpenRead(assemblyPath);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata) return;
            var reader = pe.GetMetadataReader();
            var handle = MetadataTokens.UserStringHandle(1);
            while (!handle.IsNil)
            {
                string literal = reader.GetUserString(handle);
                if (!string.IsNullOrWhiteSpace(literal) && literal.Length <= 260)
                {
                    enqueueId(literal.Trim());
                    if (literal.Contains("Assets/", StringComparison.OrdinalIgnoreCase) ||
                        literal.Contains("Assets\\", StringComparison.OrdinalIgnoreCase))
                    {
                        scanText(literal);
                    }
                }
                handle = reader.GetNextHandle(handle);
            }
        }
        catch { /* non-.NET or unreadable binary */ }
    }

    private static readonly Regex TokenSplitRegex = new(@"[^A-Za-z0-9_.\-/\\]+", RegexOptions.Compiled);

    private static void ScanDialogueTokens(string text, Action<string> enqueueId, Action<string> scanText)
    {
        scanText(text);
        foreach (string tok in TokenSplitRegex.Split(text))
            if (tok.Length >= 3) enqueueId(tok);
    }

    private static void ScanMapYaml(string yaml, Action<string> enqueueId, Action<string> scanText)
    {
        scanText(yaml);
        try
        {
            var stream = new YamlStream();
            using var reader = new StringReader(yaml);
            stream.Load(reader);
            if (stream.Documents.Count == 0) return;
            WalkYamlNode(stream.Documents[0].RootNode, enqueueId, scanText);
        }
        catch { /* regex scan already ran */ }
    }

    private static void WalkYamlNode(YamlNode node, Action<string> enqueueId, Action<string> scanText)
    {
        switch (node)
        {
            case YamlScalarNode s when !string.IsNullOrWhiteSpace(s.Value):
                enqueueId(s.Value);
                scanText(s.Value);
                break;
            case YamlSequenceNode seq:
                foreach (var child in seq.Children) WalkYamlNode(child, enqueueId, scanText);
                break;
            case YamlMappingNode map:
                foreach (var (_, v) in map.Children) WalkYamlNode(v, enqueueId, scanText);
                break;
        }
    }

    private static void WalkObject(object? value, Action<string> scanText)
    {
        switch (value)
        {
            case string s:
                scanText(s);
                break;
            case Dictionary<string, object> sd:
                foreach (var v in sd.Values) WalkObject(v, scanText);
                break;
            case Dictionary<object, object> od:
                foreach (var v in od.Values) WalkObject(v, scanText);
                break;
            case System.Collections.IEnumerable seq:
                foreach (var item in seq) WalkObject(item, scanText);
                break;
        }
    }

    private static List<string> ExtractDocIds(string yaml)
    {
        var ids = new List<string>();
        try
        {
            var docs = YamlPatchOps.ParseDocumentList(yaml);
            if (docs == null) return ids;
            foreach (var d in docs)
                if (d.TryGetValue("id", out var idObj) && idObj is string id && id.Length > 0)
                    ids.Add(id);
        }
        catch { }
        return ids;
    }

    /// <summary>
    /// Filters top-level sequence entries in a YAML prototype file, retaining only blocks whose <c>id</c> is reachable
    /// (and not deleted) plus any <c>prototypeDelete</c> rule blocks.
    /// </summary>
    private static (string FilteredYaml, int Kept, int Stripped) FilterYamlFile(
        string yaml,
        HashSet<string> reachableIds,
        IReadOnlyCollection<string> deletedEntityIds)
    {
        try
        {
            var stream = new YamlStream();
            using var reader = new StringReader(yaml);
            stream.Load(reader);
            if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlSequenceNode seq)
                return (string.Empty, 0, 0);

            var keptSeq = new YamlSequenceNode();
            int kept = 0, stripped = 0;

            foreach (var child in seq.Children)
            {
                if (child is not YamlMappingNode map) continue;

                string? typeVal = GetScalar(map, "type");
                string? idVal = GetScalar(map, "id");
                bool isDelete = GetScalar(map, "delete")?.Equals("true", StringComparison.OrdinalIgnoreCase) == true;

                if (string.Equals(typeVal, "prototypeDelete", StringComparison.OrdinalIgnoreCase) || isDelete)
                {
                    keptSeq.Add(map);
                    kept++;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(idVal))
                {
                    keptSeq.Add(map);
                    kept++;
                    continue;
                }

                bool isDeletedEntity = string.Equals(typeVal, "entity", StringComparison.OrdinalIgnoreCase)
                    && deletedEntityIds.Contains(idVal, StringComparer.OrdinalIgnoreCase);

                if (!isDeletedEntity && reachableIds.Contains(idVal))
                {
                    keptSeq.Add(map);
                    kept++;
                }
                else
                {
                    stripped++;
                }
            }

            if (kept == 0) return (string.Empty, 0, stripped);

            var outStream = new YamlStream(new YamlDocument(keptSeq));
            using var sw = new StringWriter();
            outStream.Save(sw, assignAnchors: false);
            return (sw.ToString(), kept, stripped);
        }
        catch
        {
            return (yaml, 1, 0);
        }
    }

    private static string? GetScalar(YamlMappingNode map, string key)
    {
        foreach (var (k, v) in map.Children)
        {
            if (k is YamlScalarNode ks && string.Equals(ks.Value, key, StringComparison.OrdinalIgnoreCase) && v is YamlScalarNode vs)
                return vs.Value;
        }
        return null;
    }
}

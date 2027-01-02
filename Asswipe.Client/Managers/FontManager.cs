using System.Numerics;
using Asswipe.Shared.Prototypes.UI;
using Asswipe.Shared.YAML;
using FontStashSharp;

namespace Asswipe.Client.Managers;

/// <summary>
/// Loads and caches TrueType/OpenType fonts through FontStashSharp.
///
/// - Every <see cref="FontPrototype"/> is loaded once at startup: file bytes are read a single time and handed to a
///   <see cref="FontSystem"/>. Font systems are shared between prototypes that point at the same files/settings.
/// - <see cref="GetFont"/> returns FontStashSharp's per-size cached <see cref="SpriteFontBase"/>; glyphs are
///   rasterized lazily into atlas pages created through the UI renderer's texture manager, so drawing cached
///   text causes no file I/O and no new allocations on the GPU side.
/// - Missing or invalid files are logged with the prototype id and path; lookups fall back to
///   <see cref="DefaultFontId"/> (with one warning per unknown id).
/// </summary>
public sealed class FontManager : EngineClass, IDisposable
{
    [Dependency] private PrototypeManager _proto = default!;

    public const string DefaultFontId = "default";
    public const float DefaultDpi = 96f;

    private readonly Dictionary<string, FontSystem> _systemsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FontPrototype> _prototypesById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FontSystem> _systemsByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _warnedIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public IReadOnlyCollection<string> LoadedFontIds => _systemsById.Keys;

    /// <summary>Loads every FontPrototype registered in the PrototypeManager.</summary>
    public void Initialize()
    {
        if (!_proto._dataPrototypes.TryGetValue(typeof(FontPrototype), out var fonts) || fonts.Count == 0)
        {
            LogWarning("No FontPrototypes registered; widget text will not render. Add a 'type: font' prototype.");
            return;
        }

        foreach (var (id, protoObj) in fonts)
        {
            var proto = (FontPrototype)protoObj;
            _prototypesById[id] = proto;

            var system = LoadFontSystem(proto);
            if (system != null)
            {
                _systemsById[id] = system;
                LogInfo($"Loaded font '{id}' from '{proto.Path}'.");
            }
        }

        if (!_systemsById.ContainsKey(DefaultFontId) && _systemsById.Count > 0)
            LogWarning($"No font with id '{DefaultFontId}' loaded; unknown font ids will fall back to '{_systemsById.Keys.First()}'.");
    }

    /// <summary>Returns the FontSystem for a font id, or null if it failed to load.</summary>
    public FontSystem? GetFontSystem(string? fontId) => ResolveSystem(fontId, out _);

    /// <summary>Font at a pixel size (FontStashSharp caches one SpriteFontBase per size).</summary>
    public SpriteFontBase? GetFont(string? fontId, float pixelSize = 0f)
    {
        var system = ResolveSystem(fontId, out var proto);
        if (system == null) return null;

        if (pixelSize <= 0f)
            pixelSize = proto?.DefaultSize ?? 16f;

        // Quantize to half pixels so animated/float sizes do not create unbounded size caches.
        pixelSize = MathF.Max(1f, MathF.Round(pixelSize * 2f) / 2f);
        return system.GetFont(pixelSize);
    }

    /// <summary>Font at a typographic point size (1pt = 1/72in) for a given DPI.</summary>
    public SpriteFontBase? GetFontByPoints(string? fontId, float points, float dpi = DefaultDpi) => GetFont(fontId, PointsToPixels(points, dpi));

    public static float PointsToPixels(float points, float dpi = DefaultDpi) => points * dpi / 72f;
    public static float PixelsToPoints(float pixels, float dpi = DefaultDpi) => pixels * 72f / dpi;

    /// <summary>Measures text in pixels (width, at least one line height) without drawing it.</summary>
    public Vector2 MeasureString(string? fontId, float pixelSize, string text)
    {
        if (string.IsNullOrEmpty(text)) return Vector2.Zero;
        var font = GetFont(fontId, pixelSize);
        return font == null ? Vector2.Zero : MeasureText(font, text);
    }

    /// <summary>
    /// Text block size for layout: FontStashSharp's MeasureString height is the glyph ink bounds, so it is
    /// widened to the font's line height to keep rows of text the same height regardless of their letters.
    /// </summary>
    public static Vector2 MeasureText(SpriteFontBase font, string text)
    {
        Vector2 size = font.MeasureString(text);
        return new Vector2(size.X, MathF.Max(size.Y, font.LineHeight));
    }

    /// <summary>
    /// Loads a font file directly (outside of prototypes), cached by path. Returns null and logs on failure.
    /// </summary>
    public FontSystem? LoadFromPath(string path, int atlasSize = 1024)
    {
        var proto = new FontPrototype { ID = path, Path = path, AtlasSize = atlasSize };
        return LoadFontSystem(proto);
    }

    private FontSystem? ResolveSystem(string? fontId, out FontPrototype? proto)
    {
        proto = null;
        string id = string.IsNullOrEmpty(fontId) ? DefaultFontId : fontId;

        if (_systemsById.TryGetValue(id, out var system))
        {
            _prototypesById.TryGetValue(id, out proto);
            return system;
        }

        if (_warnedIds.Add(id))
            LogWarning($"Font '{id}' is not loaded; falling back to '{DefaultFontId}'.");

        if (_systemsById.TryGetValue(DefaultFontId, out system))
        {
            _prototypesById.TryGetValue(DefaultFontId, out proto);
            return system;
        }

        // Last resort: any loaded font.
        foreach (var (anyId, anySystem) in _systemsById)
        {
            _prototypesById.TryGetValue(anyId, out proto);
            return anySystem;
        }

        return null;
    }

    private FontSystem? LoadFontSystem(FontPrototype proto)
    {
        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(proto.Path)) paths.Add(proto.Path);
        paths.AddRange(proto.FallbackPaths.Where(p => !string.IsNullOrWhiteSpace(p)));

        if (paths.Count == 0)
        {
            LogError($"Font '{proto.ID}' has no 'path'.");
            return null;
        }

        string cacheKey = string.Join("|", paths.Select(Path.GetFullPath)) + $"|{proto.AtlasSize}|{proto.ResolutionFactor}|{proto.UseKernings}";
        if (_systemsByKey.TryGetValue(cacheKey, out var cached))
            return cached;

        var settings = new FontSystemSettings
        {
            TextureWidth = Math.Clamp(proto.AtlasSize, 64, 8192),
            TextureHeight = Math.Clamp(proto.AtlasSize, 64, 8192),
            PremultiplyAlpha = false, // UI pipeline uses straight alpha (SrcAlpha, OneMinusSrcAlpha)
            FontResolutionFactor = MathF.Max(0.25f, proto.ResolutionFactor),
            KernelWidth = 0,
            KernelHeight = 0
        };

        var system = new FontSystem(settings) { UseKernings = proto.UseKernings };
        int added = 0;

        foreach (string rawPath in paths)
        {
            string path = Asswipe.Shared.Engine.AssetPaths.Resolve(rawPath);
            if (!File.Exists(path))
            {
                LogError($"Font '{proto.ID}': file not found at '{path}' (resolved '{Path.GetFullPath(path)}').");
                continue;
            }

            byte[] data;
            try
            {
                data = File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                LogError($"Font '{proto.ID}': failed to read '{path}': {ex.Message}");
                continue;
            }

            if (!LooksLikeFontFile(data))
            {
                LogError($"Font '{proto.ID}': '{path}' is not a TrueType/OpenType font (bad header).");
                continue;
            }

            try
            {
                system.AddFont(data);
                added++;
            }
            catch (Exception ex)
            {
                LogError($"Font '{proto.ID}': FontStashSharp rejected '{path}': {ex.Message}");
            }
        }

        if (added == 0)
        {
            system.Dispose();
            return null;
        }

        _systemsByKey[cacheKey] = system;
        return system;
    }

    /// <summary>sfnt version tags: TrueType 0x00010000, 'true', OpenType/CFF 'OTTO', collection 'ttcf'.</summary>
    private static bool LooksLikeFontFile(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12) return false;
        uint tag = (uint)(data[0] << 24 | data[1] << 16 | data[2] << 8 | data[3]);
        return tag is 0x00010000 or 0x74727565 /* true */ or 0x4F54544F /* OTTO */ or 0x74746366 /* ttcf */;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var system in _systemsByKey.Values)
            system.Dispose();

        _systemsByKey.Clear();
        _systemsById.Clear();
    }
}

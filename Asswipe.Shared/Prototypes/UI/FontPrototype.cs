using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.UI;

/// <summary>
/// A TrueType/OpenType font family loaded through FontStashSharp.
///
/// <code>
/// - type: font
///   id: default
///   path: Assets/Fonts/BlackOpsOne/BlackOpsOne-Regular.ttf
///   fallbackPaths: []          # optional extra .ttf files searched for missing glyphs
///   defaultSize: 18            # pixels
/// </code>
/// </summary>
public class FontPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Primary .ttf/.otf file, relative to the working directory.</summary>
    public string Path = string.Empty;

    /// <summary>Additional font files added to the same FontSystem (used for glyphs the primary font lacks).</summary>
    public List<string> FallbackPaths = new();

    /// <summary>Pixel size used when a widget does not specify one.</summary>
    public float DefaultSize = 16f;

    /// <summary>Glyph atlas page size in pixels (square). New pages are created automatically when full.</summary>
    public int AtlasSize = 1024;

    /// <summary>Rasterization oversampling; values above 1 give crisper text at the cost of atlas space.</summary>
    public float ResolutionFactor = 1f;

    public bool UseKernings = true;
}

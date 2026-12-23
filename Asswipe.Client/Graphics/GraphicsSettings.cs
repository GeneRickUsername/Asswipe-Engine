using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Client.Graphics;

public enum GraphicsQuality : byte { Low, Medium }

/// <summary>Something that may be switched off on its own, in Options > Graphics or with the console command <c>graphics</c>.</summary>
public sealed record GraphicsEffect(string Id, string Label, Func<GraphicsSettings, bool> Get, Action<GraphicsSettings, bool> Set);

/// <summary>This player's graphics choices, kept in <c>&lt;user config&gt;/AsswipeEngine/graphics.yml</c>.</summary>
public sealed class GraphicsSettings
{
    /// <summary>All lights throw shadows.</summary>
    public const int AllShadows = 1024;

    public GraphicsQuality Quality { get; set; } = GraphicsQuality.Medium;

    /// <summary>Lamps, the strongest at each place, that throw shadows there. The sun always does.</summary>
    [YamlIgnore] public int ShadowedLamps => Quality == GraphicsQuality.Low ? 2 : AllShadows;
    /// <summary>Share of the rays for bounced light that are traced in a frame.</summary>
    [YamlIgnore] public float BounceLightEffort => Quality == GraphicsQuality.Low ? 0.5f : 1f;

    // ---- what may be switched off on its own
    /// <summary>Low quality mirrors only the light from each side, without rays.</summary>
    public bool Reflections { get; set; } = true;
    public bool LampHalos { get; set; } = true;
    public bool Bloom { get; set; } = true;
    public bool LensFlares { get; set; } = true;
    public bool DepthOfField { get; set; } = true;
    public bool HeatHaze { get; set; } = true;
    public bool SmoothEdges { get; set; } = true;
    [YamlIgnore] public bool TracedReflections => Quality != GraphicsQuality.Low;

    public static IReadOnlyList<GraphicsEffect> Effects { get; } =
    [
        new("reflections", "Reflections", s => s.Reflections, (s, on) => s.Reflections = on),
        new("halos", "Halos around lamps", s => s.LampHalos, (s, on) => s.LampHalos = on),
        new("bloom", "Bloom and glare of lights", s => s.Bloom, (s, on) => s.Bloom = on),
        new("flares", "Lens flares and dirt", s => s.LensFlares, (s, on) => s.LensFlares = on),
        new("focus", "Depth of field", s => s.DepthOfField, (s, on) => s.DepthOfField = on),
        new("heat", "Heat distortion", s => s.HeatHaze, (s, on) => s.HeatHaze = on),
        new("fxaa", "Smooth edges (FXAA)", s => s.SmoothEdges, (s, on) => s.SmoothEdges = on),
    ];

    /// <summary>Where they are saved (tests point it elsewhere).</summary>
    public static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "AsswipeEngine", "graphics.yml");

    /// <summary>The saved choices, or the defaults when there are none or they can't be read.</summary>
    public static GraphicsSettings Load(Action<string> warn)
    {
        try
        {
            if (File.Exists(FilePath))
                return new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).IgnoreUnmatchedProperties().Build()
                    .Deserialize<GraphicsSettings>(File.ReadAllText(FilePath)) ?? new GraphicsSettings();
        }
        catch (Exception ex) { warn($"Could not read '{FilePath}': {ex.Message}"); }
        return new GraphicsSettings();
    }

    public void Save(Action<string> warn)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, new SerializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build().Serialize(this));
        }
        catch (Exception ex) { warn($"Could not save '{FilePath}': {ex.Message}"); }
    }
}

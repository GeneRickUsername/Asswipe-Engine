using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

public class BiomePrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public Vector4 Color;

    /// <summary>Ground texture of this biome.</summary>
    public GroundLayer Ground = GroundLayer.Soil;

    /// <summary>Tints <see cref="Color"/> blends towards where the texture's two color masks are set.</summary>
    public Vector4 ColorB = new(0.4f, 0.33f, 0.25f, 1f);
    public Vector4 ColorC = new(0.3f, 0.3f, 0.28f, 1f);
    public float Precipitation;
    public float Temperature;
}
using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

/// <summary>One species scatter rule inside a <see cref="BiomePrototype"/>.</summary>
public sealed class BiomeFoliageEntry
{
    /// <summary>ID of a <see cref="Nature.FoliageSpeciesPrototype"/>.</summary>
    public string Species { get; set; } = string.Empty;

    /// <summary>Expected instances per hectare (10,000 m² = 100 m × 100 m) before clumping and slope rejection.</summary>
    public float DensityPerHectare { get; set; } = 40f;

    /// <summary>Wavelength (m) of macro clumping noise that carves natural glades and dense groves.</summary>
    public float ClusterScale { get; set; } = 140f;

    /// <summary>0 = uniform distribution, 0.5+ = groves separated by open clearings.</summary>
    public float ClusterThreshold { get; set; } = 0.25f;

    /// <summary>Biome color tint multiplied onto this species' foliage (white = unchanged).</summary>
    public Vector4 Tint { get; set; } = Vector4.One;
}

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

    /// <summary>Procedural foliage and rock species scattered in this biome.</summary>
    public List<BiomeFoliageEntry> Foliage { get; set; } = new();
}

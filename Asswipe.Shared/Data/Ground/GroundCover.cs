using System.Numerics;
using Asswipe.Shared.Prototypes;

namespace Asswipe.Shared.Data.Ground;

/// <summary>What the ground of a planet is covered with. It is what is drawn there (terrain.frag), but for the soft borders.</summary>
public static class GroundCover
{
    /// <summary>From here on it is bare rock: how much it leans (1 less the cosine), and how far under the sea it is as a share of the relief. The middle of what the shader blends over.</summary>
    private const float Steep = 0.21f, SeaFloor = 0.01f;
    /// <summary>Biomes have degrees from -this to this.</summary>
    private const float Degrees = 150f;

    /// <param name="faces">How much it faces up: 1 is level.</param>
    /// <param name="under">How far it is under the sea, as a share of the relief.</param>
    public static GroundLayer Of(in GroundPoint point, float faces, float under, IEnumerable<BiomePrototype> biomes)
    {
        if (1f - faces > Steep || under > SeaFloor) return GroundLayer.Rock;
        var (found, best) = (GroundLayer.Soil, float.MaxValue);
        foreach (var biome in biomes)
        {
            float off = Vector2.DistanceSquared(new(point.Rain, point.Warmth), new(biome.Precipitation, Math.Clamp((biome.Temperature + Degrees) / (2f * Degrees), 0f, 1f)));
            if (off < best) (found, best) = (biome.Ground, off);
        }
        return found;
    }
}

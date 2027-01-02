using System.Numerics;
using Asswipe.Shared.Prototypes.Nature;

namespace Asswipe.Client.Systems.Editor;

/// <summary>A colour of a plant that can be picked.</summary>
public sealed record PlantColor(string Label, Func<PlantDesignPrototype, Vector3> Get, Action<PlantDesignPrototype, Vector3> Set)
{
    public static readonly PlantColor[] All =
    [
        new("Leaf", d => d.LeafColor, (d, c) => d.LeafColor = c),
        new("Leaf tip", d => d.LeafTipColor, (d, c) => d.LeafTipColor = c),
        new("Stem", d => d.StemColor, (d, c) => d.StemColor = c),
        new("Vines and stalks", d => d.VineColor, (d, c) => d.VineColor = c),
        new("Petal", d => d.PetalColor, (d, c) => d.PetalColor = c),
        new("Petal tip", d => d.PetalTipColor, (d, c) => d.PetalTipColor = c),
        new("Flower middle", d => d.CoreColor, (d, c) => d.CoreColor = c),
    ];

    /// <summary>Hue, strength and brightness, each 0 to 1. <paramref name="was"/> gives the hue of a grey, which has none.</summary>
    public static Vector3 ToHsv(Vector3 c, Vector3 was)
    {
        float high = MathF.Max(c.X, MathF.Max(c.Y, c.Z)), range = high - MathF.Min(c.X, MathF.Min(c.Y, c.Z));
        if (high < 1e-4f) return was with { Z = 0f };
        if (range < 1e-4f) return new Vector3(was.X, 0f, high);
        float hue = high == c.X ? (c.Y - c.Z) / range : high == c.Y ? 2f + (c.Z - c.X) / range : 4f + (c.X - c.Y) / range;
        return new Vector3((hue / 6f + 1f) % 1f, range / high, high);
    }

    public static Vector3 FromHsv(Vector3 hsv)
    {
        float Channel(float n)
        {
            float k = (n + hsv.X * 6f) % 6f;
            return hsv.Z * (1f - hsv.Y * Math.Clamp(MathF.Min(k, 4f - k), 0f, 1f));
        }
        return new Vector3(Channel(5f), Channel(3f), Channel(1f));
    }
}

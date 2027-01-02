using System.Numerics;

namespace Asswipe.Client.Graphics;

/// <summary>The colours houses come in (linear RGB): two that mix, and one for the cracks and dirt.</summary>
public static class HousePalette
{
    /// <summary>A named colour. <paramref name="InTowns"/>: towns pick it for houses that don't say.</summary>
    public sealed record Entry(string Name, Vector3 A, Vector3 B, Vector3 C, bool InTowns = true);

    /// <summary>Authentic chalky Old-World European limewash / adobe (Kalkputz).</summary>
    public static readonly Entry[] Walls =
    [
        new("Warm ivory", new(0.56f, 0.50f, 0.40f), new(0.74f, 0.68f, 0.56f), new(0.24f, 0.17f, 0.11f)),
        new("Chalky cream", new(0.60f, 0.52f, 0.37f), new(0.76f, 0.68f, 0.52f), new(0.28f, 0.19f, 0.12f)),
        new("Dusty rose", new(0.50f, 0.25f, 0.17f), new(0.66f, 0.38f, 0.27f), new(0.22f, 0.11f, 0.07f)),
        new("Pale ochre", new(0.58f, 0.42f, 0.24f), new(0.74f, 0.56f, 0.35f), new(0.26f, 0.16f, 0.09f)),
        new("Limestone", new(0.45f, 0.42f, 0.36f), new(0.62f, 0.58f, 0.50f), new(0.20f, 0.17f, 0.13f)),
        new("Soft apricot", new(0.60f, 0.42f, 0.30f), new(0.76f, 0.58f, 0.44f), new(0.26f, 0.16f, 0.10f)),
        new("Golden ochre", new(0.62f, 0.34f, 0.07f), new(0.80f, 0.50f, 0.15f), new(0.27f, 0.12f, 0.03f), InTowns: false),
        new("Burnt orange", new(0.52f, 0.17f, 0.035f), new(0.70f, 0.28f, 0.07f), new(0.22f, 0.07f, 0.02f), InTowns: false),
    ];

    /// <summary>Fired clay roof tiles.</summary>
    public static readonly Entry[] Tiles =
    [
        new("Terracotta", new(0.42f, 0.070f, 0.016f), new(0.66f, 0.185f, 0.028f), new(0.16f, 0.032f, 0.012f)),
        new("Dark cinnabar", new(0.32f, 0.055f, 0.015f), new(0.54f, 0.135f, 0.025f), new(0.16f, 0.032f, 0.012f)),
        new("Weathered brown", new(0.16f, 0.070f, 0.035f), new(0.28f, 0.130f, 0.065f), new(0.07f, 0.035f, 0.020f), InTowns: false),
        new("Copper green", new(0.10f, 0.27f, 0.18f), new(0.19f, 0.43f, 0.30f), new(0.05f, 0.12f, 0.08f), InTowns: false),
    ];

    /// <summary>The colour called <paramref name="name"/>, or else the one that a town picks with <paramref name="pick"/>.</summary>
    public static (Vector3 A, Vector3 B, Vector3 C) Of(Entry[] from, string name, int pick)
    {
        var found = from.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (found == null)
        {
            var usual = from.Where(e => e.InTowns).ToArray();
            found = usual[pick % usual.Length];
        }
        return (found.A, found.B, found.C);
    }
}

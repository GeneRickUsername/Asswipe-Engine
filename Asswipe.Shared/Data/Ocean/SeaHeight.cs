using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ocean;

/// <summary>How the waves lie on the ball that a planet's sea is, without a graphics card. The tiles are put on it as in ocean.glsl.</summary>
public static class SeaHeight
{
    /// <summary>The water that is at a place comes from beside it. This often it is looked for again.</summary>
    private const int Tries = 2;
    /// <summary>In water shallower than this (m) waves break and stop.</summary>
    private const double Breaks = 0.5;

    /// <summary>How high the water is over the still sea at a place (m), and how fast it goes there (m/s, along the planet's axes).</summary>
    /// <param name="up">From the middle of the planet to the place, one long.</param>
    /// <param name="radius">Of the sea (m).</param>
    /// <param name="depth">Of the water there (m).</param>
    /// <param name="choppiness">As in <c>OceanComponent</c>.</param>
    public static float At(WaveGrid waves, in Vector3D<double> up, double radius, float depth, float choppiness, out Vector3D<double> speed)
    {
        speed = default;
        if (depth <= 0f) return 0f;
        var from = up;
        for (int i = 0; ; i++)
        {
            var (moved, goes) = Moved(waves, from, radius, depth, choppiness);
            double height = Vector3D.Dot(moved, up);
            speed = goes;
            if (i == Tries) return (float)height;
            from = Vector3D.Normalize(up * radius - (moved - up * height));
        }
    }

    /// <summary>How far a point of the still sea is moved (m), and how fast it goes (m/s), along the planet's axes.</summary>
    public static (Vector3D<double> Shift, Vector3D<double> Speed) Moved(WaveGrid waves, in Vector3D<double> n, double radius, float depth, float choppiness)
    {
        var weights = Sides(n);
        var (place, away) = (n * radius, n);
        Vector3D<double> shift = default, speed = default;
        for (int side = 0; side < 3; side++)
        {
            if (weights[side] <= 0.0) continue;
            var (u, v) = Axes(side, n);
            for (int cascade = 0; cascade < WaveGrid.Cascades; cascade++)
            {
                double wide = waves.Spectrum.Tile(cascade);
                double x = Vector3D.Dot(place, u) + 0.37 * side * wide, y = Vector3D.Dot(place, v) + 0.61 * side * wide;
                var (went, goes) = waves.At(cascade, new Vector2((float)(x - Math.Floor(x / wide) * wide), (float)(y - Math.Floor(y / wide) * wide)));
                double kept = weights[side] * Math.Tanh(waves.Spectrum.MainWave[cascade] * depth);
                // Shallow-water surf surge (0.2..5.5 m depth): waves push shoreward/seaward stronger in the surf zone while preserving deep-water height.
                double shoal = cascade < 2 && depth < 5.5f
                    ? Math.Clamp((depth - 0.15) / 1.1, 0.0, 1.0) * (1.0 - Math.Clamp((depth - 2.2) / 3.3, 0.0, 1.0))
                    : 0.0;
                double surfSpeed = weights[side] * Math.Min(depth / Breaks, 1.0) * (1.0 + 0.12 * shoal);
                Vector3D<double> OnBall(Vector3 wave, double level)
                {
                    var along = (u * wave.X + v * wave.Z) * choppiness;
                    return (along - away * Vector3D.Dot(along, away)) * level + away * (wave.Y * kept);
                }
                shift += OnBall(went, kept);
                // Shallow water goes to and fro faster as waves shoal into surf bores, then draws back as undertow.
                speed += OnBall(goes, surfSpeed);
            }
        }
        return (shift, speed);
    }

    private static Vector3D<double> Sides(in Vector3D<double> n)
    {
        static double Weight(double v) => Math.Pow(Math.Max(Math.Abs(v) - 0.4, 0), 2);
        return Vector3D.Normalize(new Vector3D<double>(Weight(n.X), Weight(n.Y), Weight(n.Z)));
    }

    private static (Vector3D<double> U, Vector3D<double> V) Axes(int side, in Vector3D<double> n) => side switch
    {
        0 => (new(0, 0, n.X < 0 ? -1 : 1), Vector3D<double>.UnitY),
        1 => (Vector3D<double>.UnitX, Vector3D<double>.UnitZ),
        _ => (new(n.Z < 0 ? 1 : -1, 0, 0), Vector3D<double>.UnitY)
    };
}

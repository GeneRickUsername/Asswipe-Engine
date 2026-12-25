using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ocean;

/// <summary>How high the waves are at a place of the ball that a planet's sea is, without a graphics card. The tiles lie on the ball as in ocean.glsl.
/// The ripples of the last cascade are left out: they are too small to matter to a camera or a boat.</summary>
public static class SeaHeight
{
    private const int Cascades = WaveSpectrum.Cascades - 1;
    /// <summary>The water that is at a place comes from beside it. This often it is looked for again.</summary>
    private const int Tries = 2;

    /// <summary>Metres over the still sea.</summary>
    /// <param name="up">From the middle of the planet to the place, one long.</param>
    /// <param name="radius">Of the sea (m).</param>
    /// <param name="depth">Of the water there (m).</param>
    /// <param name="choppiness">As in <c>OceanComponent</c>.</param>
    public static float At(WaveSpectrum waves, in Vector3D<double> up, double radius, float depth, float choppiness, double time)
    {
        if (depth <= 0f) return 0f;
        var from = up;
        for (int i = 0; ; i++)
        {
            var moved = Moved(waves, from, radius, depth, choppiness, time);
            double height = Vector3D.Dot(moved, up);
            if (i == Tries) return (float)height;
            from = Vector3D.Normalize(up * radius - (moved - up * height));
        }
    }

    /// <summary>How far a point of the still sea is moved, along the planet's axes (m).</summary>
    public static Vector3D<double> Moved(WaveSpectrum waves, in Vector3D<double> n, double radius, float depth, float choppiness, double time)
    {
        var weights = Sides(n);
        var place = n * radius;
        Vector3D<double> sum = default;
        for (int side = 0; side < 3; side++)
        {
            if (weights[side] <= 0.0) continue;
            var (u, v) = Axes(side, n);
            for (int cascade = 0; cascade < Cascades; cascade++)
            {
                double wide = waves.Tile(cascade);
                double x = Vector3D.Dot(place, u) + 0.37 * side * wide, y = Vector3D.Dot(place, v) + 0.61 * side * wide;
                var wave = waves.At(cascade, new Vector2((float)(x - Math.Floor(x / wide) * wide), (float)(y - Math.Floor(y / wide) * wide)), time);
                double kept = weights[side] * Math.Tanh(waves.MainWave[cascade] * depth);
                var along = (u * wave.Shift.X + v * wave.Shift.Y) * choppiness;
                sum += (along - n * Vector3D.Dot(along, n) + n * wave.Height) * kept;
            }
        }
        return sum;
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

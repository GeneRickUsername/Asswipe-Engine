using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ocean;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Ocean;

/// <summary>What the shaders know of a sea that is seen from one point (Sea in ocean.glsl).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuSea
{
    public Vector4 Up, East, North, Turn;
    public Vector4 Tile0, Tile1, Tile2;
    public Vector4 Cascade0, Cascade1, Cascade2;
    public Vector4 Look, Deep, Shallow;
    /// <summary>After this time (s) the streaks begin anew, unseen: it is a whole number of DRIFTS in ocean.frag.</summary>
    private const double FlowPeriod = 8 * 512;
    public uint Rings, Spokes, Clear, Unused;

    /// <param name="eye">From the middle of the planet, along its axes (m).</param>
    /// <param name="turn">From the planet's axes to those of the view.</param>
    /// <param name="radius">Of the sea (m).</param>
    /// <param name="floor">How far the deepest ground is from the middle (m).</param>
    /// <param name="dry">Where the ground is this far over the sea there is none (m).</param>
    /// <param name="time">Of the shared clock (s).</param>
    public static GpuSea From(in OceanComponent ocean, WaveSpectrum spectrum, in Vector3D<double> eye, Quaternion turn, double radius, double floor, float dry, double time)
    {
        double far = eye.Length;
        var up = far > 1e-6 ? eye / far : Vector3D<double>.UnitY;
        var east = Vector3D.Normalize(Vector3D.Cross(Math.Abs(up.Y) < 0.99 ? Vector3D<double>.UnitY : Vector3D<double>.UnitX, up));
        var north = Vector3D.Cross(up, east);
        var below = up * radius;

        Vector4 Tile(int cascade)
        {
            double wide = spectrum.Tile(cascade);
            static float Rest(double v) => (float)(v - Math.Floor(v));
            return new Vector4(Rest(below.X / wide), Rest(below.Y / wide), Rest(below.Z / wide), (float)wide);
        }

        return new GpuSea
        {
            Up = new Vector4(up.ToFloat(), (float)(far - radius)),
            East = new Vector4(east.ToFloat(), (float)radius),
            North = new Vector4(north.ToFloat(), (float)Reach(far, radius, floor, spectrum.SignificantHeight)),
            Turn = new Vector4(turn.X, turn.Y, turn.Z, turn.W),
            Tile0 = Tile(0), Tile1 = Tile(1), Tile2 = Tile(2),
            Cascade0 = new Vector4(spectrum.MainWave[0], spectrum.SlopeVariance[0], dry, 0f),
            Cascade1 = new Vector4(spectrum.MainWave[1], spectrum.SlopeVariance[1], (float)(time % FlowPeriod), 0f),
            Cascade2 = new Vector4(spectrum.MainWave[2], spectrum.SlopeVariance[2], ocean.CurrentSpeed > 0f ? ocean.Streaks / ocean.CurrentSpeed : 0f, 0f),
            Look = new Vector4(ocean.Choppiness, ocean.WaveReach, ocean.Roughness, ocean.ClearDepth),
            Deep = new Vector4(ocean.DeepColor, ocean.FoamFrom),
            Shallow = new Vector4(ocean.ShallowColor, ocean.FoamFull)
        };
    }

    /// <summary>How far round the planet water can be seen (radians): crests a little past the horizon too, and from under water as far as the floor's
    /// curve lets one look.</summary>
    /// <param name="far">From the eye to the middle of the planet (m).</param>
    /// <param name="crest">How high the highest waves are over the sea (m).</param>
    public static double Reach(double far, double radius, double floor, double crest)
    {
        static double Horizon(double ball, double from) => from > ball ? Math.Acos(ball / from) : 0;
        double ball = Math.Clamp(far >= radius ? radius : floor, 1, radius);
        // Wrap cleanly past the geometric horizon on large planets (including sub-sea-level basins & coarse outer rings)
        // while keeping small test planets within their exact geometric crest reach.
        double margin = Math.Max(crest, radius > 10000.0 ? 28.0 : 0.0);
        return Math.Min(Horizon(ball, Math.Max(far, ball)) + Horizon(ball, radius + margin), Math.PI * 0.95);
    }
}

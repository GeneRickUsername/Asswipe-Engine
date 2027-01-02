using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Ground;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ocean;

/// <summary>What the currents of a sea are made from (<c>OceanComponent</c>).</summary>
/// <param name="Speed">Only a twentieth of the sea flows faster than this (m/s).</param>
/// <param name="Edge">How wide the strong currents along the west side of a sea are (radians round the planet).</param>
/// <param name="Eddies">How strong the whirls are beside the great currents.</param>
public readonly record struct CurrentSettings(float Speed, float Edge, float Eddies, int Seed);

/// <summary>
/// Where the water of a planet's sea flows: a map like that of the ground (<see cref="PlanetGround"/>), made once from the planet's settings, so everyone has the same.
/// <para>Winds blow west at the equator and the poles and east in between, and turn the sea between two coasts in great rings. As the planet spins, those are pressed
/// against the west side, where they run narrow and fast (Stommel, 1948). Whirls come on top. Water goes round land and never into it, since the flow
/// follows the lines of equal height of one smooth function that is the same all along a coast.</para>
/// </summary>
public sealed class CurrentMap
{
    /// <summary>Points round the equator and from pole to pole. The first goes east from the X axis, the second north.</summary>
    public const int Width = 256, High = Width / 2;
    private const int Rounds = 500;
    private const float Ahead = 1.85f, Cell = MathF.PI / High;
    /// <summary>Nothing flows faster than this many times the usual most.</summary>
    private const float Fastest = 2f;
    /// <summary>Whirls in a radian, about, and how deep (share of the relief) the sea is where they are whole.</summary>
    private const double EddySize = 7;
    private const float EddyDepth = 0.08f;

    private readonly Vector3[] _flows = new Vector3[Width * High];

    /// <summary>The flow (m/s, along the planet's axes) at every point, south first.</summary>
    public ReadOnlySpan<Vector3> Flows => _flows;

    public CurrentMap(PlanetGround ground, double level, float relief, in CurrentSettings settings)
        : this(direction => ground.Climate.HasVariableWaterLevels
            ? ground.WaterDepthAt(direction, ground.At(direction, ground.Radius * Cell).Height)
            : (float)(level - ground.At(direction, ground.Radius * Cell).Height), relief, settings) { }

    /// <param name="depth">How deep the water is in a direction (m), 0 and less on land.</param>
    public CurrentMap(Func<Vector3D<double>, float> depth, float relief, in CurrentSettings settings)
    {
        var deep = new float[Width * High];
        Parallel.For(0, High, row =>
        {
            for (int column = 0; column < Width; column++) deep[row * Width + column] = depth(Way(column, row));
        });
        float[] rings = Rings(deep, settings.Edge), eddies = Eddies(deep, MathF.Max(relief, 1f), settings.Seed);
        float ringSpeed = Usual(rings, deep), eddySpeed = Usual(eddies, deep);
        for (int i = 0; i < rings.Length; i++) rings[i] = (ringSpeed > 0f ? rings[i] / ringSpeed : 0f) + (eddySpeed > 0f ? eddies[i] / eddySpeed * settings.Eddies : 0f);
        float usual = Usual(rings, deep);
        if (usual <= 0f) return;
        for (int row = 0; row < High; row++)
        for (int column = 0; column < Width; column++)
        {
            if (deep[row * Width + column] <= 0f) continue;
            Vector2 flow = Flow(rings, column, row) / usual;
            float fast = flow.Length();
            if (fast > Fastest) flow *= Fastest / fast;
            var (sinEast, cosEast) = MathF.SinCos(East(column));
            var (sinNorth, cosNorth) = MathF.SinCos(North(row));
            Vector3 east = new(-sinEast, 0f, -cosEast), north = new(-sinNorth * cosEast, cosNorth, sinNorth * sinEast);
            _flows[row * Width + column] = (east * flow.X + north * flow.Y) * settings.Speed;
        }
    }

    /// <summary>The flow in a direction from the middle of the planet (m/s, along its axes).</summary>
    public Vector3 At(in Vector3D<double> up)
    {
        float u = (float)(Math.Atan2(-up.Z, up.X) / Math.Tau * Width), v = (float)((Math.Asin(Math.Clamp(up.Y, -1.0, 1.0)) / Math.PI + 0.5) * High) - 0.5f;
        float left = MathF.Floor(u), under = MathF.Floor(v);
        int column = (int)left & Width - 1, next = column + 1 & Width - 1, row = Math.Clamp((int)under, 0, High - 1), above = Math.Clamp((int)under + 1, 0, High - 1);
        Vector3 low = Vector3.Lerp(_flows[row * Width + column], _flows[row * Width + next], u - left), high = Vector3.Lerp(_flows[above * Width + column], _flows[above * Width + next], u - left);
        Vector3 flow = Vector3.Lerp(low, high, v - under), away = up.ToFloat();
        return flow - away * Vector3.Dot(flow, away);
    }

    /// <summary>Which way a point of the map is from the middle of the planet.</summary>
    public static Vector3D<double> Way(int column, int row)
    {
        var (sinEast, cosEast) = Math.SinCos(East(column));
        var (sinNorth, cosNorth) = Math.SinCos(North(row));
        return new Vector3D<double>(cosNorth * cosEast, sinNorth, -cosNorth * sinEast);
    }

    private static float East(int column) => column * Cell;
    private static float North(int row) => (row + 0.5f) * Cell - MathF.PI / 2f;

    /// <summary>What the wind makes of the sea: solves edge * laplacian(f) + df/deast = curl(wind) with f = 0 on land, by successive over-relaxation.</summary>
    private static float[] Rings(float[] deep, float edge)
    {
        var f = new float[Width * High];
        edge = MathF.Max(edge, Cell);
        static float Wind(float north) => -MathF.Cos(4f * north) * MathF.Cos(north);
        for (int round = 0; round < Rounds; round++)
        for (int row = 0; row < High; row++)
        {
            float north = North(row), cos = MathF.Cos(north), top = MathF.Max(MathF.Cos(north + Cell / 2), 0f), bottom = MathF.Max(MathF.Cos(north - Cell / 2), 0f);
            float across = edge / (Cell * Cell * cos * cos), up = edge * top / (Cell * Cell * cos), down = edge * bottom / (Cell * Cell * cos), drift = 1f / Cell;
            float curl = -(Wind(north + Cell / 2) * top - Wind(north - Cell / 2) * bottom) / (Cell * cos), whole = 2f * across + up + down + drift;
            for (int column = 0; column < Width; column++)
            {
                int i = row * Width + column;
                if (deep[i] <= 0f) continue;
                float east = f[row * Width + (column + 1 & Width - 1)], west = f[row * Width + (column - 1 & Width - 1)];
                float next = (east * (across + drift) + west * across + (row + 1 < High ? f[i + Width] * up : 0f) + (row > 0 ? f[i - Width] * down : 0f) - curl) / whole;
                f[i] += (next - f[i]) * Ahead;
            }
        }
        return f;
    }

    private static float[] Eddies(float[] deep, float relief, int seed)
    {
        var f = new float[Width * High];
        Parallel.For(0, High, row =>
        {
            for (int column = 0; column < Width; column++)
            {
                int i = row * Width + column;
                f[i] = GroundNoise.At(Way(column, row) * EddySize, (uint)seed * 0x9E3779B9u ^ 0xC3u) * Math.Clamp(deep[i] / (relief * EddyDepth), 0f, 1f);
            }
        });
        return f;
    }

    /// <summary>East and north, along the lines of equal height: the higher side is on the right.</summary>
    private static Vector2 Flow(float[] f, int column, int row)
    {
        int over = Math.Min(row + 1, High - 1), under = Math.Max(row - 1, 0);
        float north = (f[over * Width + column] - f[under * Width + column]) / ((over - under) * Cell);
        float east = (f[row * Width + (column + 1 & Width - 1)] - f[row * Width + (column - 1 & Width - 1)]) / (2f * Cell * MathF.Cos(North(row)));
        return new Vector2(-north, east);
    }

    /// <summary>The speed that only a twentieth of the sea is faster than.</summary>
    private static float Usual(float[] f, float[] deep)
    {
        var speeds = new List<float>();
        for (int row = 0; row < High; row++)
        {
            // Points lie closer together near the poles.
            int skip = Math.Max(1, (int)(1f / MathF.Cos(North(row))));
            for (int column = 0; column < Width; column += skip) if (deep[row * Width + column] > 0f) speeds.Add(Flow(f, column, row).Length());
        }
        if (speeds.Count == 0) return 0f;
        speeds.Sort();
        return speeds[(int)((speeds.Count - 1) * 0.95f)];
    }
}

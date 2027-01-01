using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Ground;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Ground;

/// <summary>Makes the triangles of a patch of ground. The finest patches have exactly the triangles that are stood on.</summary>
public static class GroundMesher
{
    public const int Points = PlanetGround.TilePoints;

    public static readonly uint[] Indices = MakeIndices();

    /// <summary>The middle of a patch, from the middle of the planet, at the height of its radius.</summary>
    public static Vector3D<double> Middle(PlanetGround ground, GroundPatch patch)
    {
        double size = 2.0 / (1 << patch.Level);
        return CubeSphere.Direction(patch.Side, (patch.X + 0.5) * size - 1, (patch.Y + 0.5) * size - 1) * ground.Radius;
    }

    public static GroundVertex[] Build(PlanetGround ground, GroundPatch patch, float relief)
    {
        const int Row = Points + 3;
        int step = ground.Steps / (Points << patch.Level), left = patch.X * Points * step, bottom = patch.Y * Points * step;
        double spacing = ground.Radius * Math.PI / 2 / ground.Steps * step;
        var middle = Middle(ground, patch);
        Span<Vector3> at = new Vector3[Row * Row];
        Span<Vector3> climate = new Vector3[Row * Row];
        // One point more on every side, for the slope at the edges.
        for (int y = 0; y < Row; y++)
        for (int x = 0; x < Row; x++)
        {
            int px = left + (x - 1) * step, py = bottom + (y - 1) * step;
            var direction = ground.Direction(patch.Side, px, py);
            // Hills too small to show between two points would only make it flicker.
            var point = ground.At(direction, step == 1 ? 0 : spacing * 1.5);
            at[y * Row + x] = (direction * (ground.Radius + point.Height) - middle).ToFloat();
            float effectiveH = ground.EffectiveHeightForTerrainShader(direction, point.Height);
            climate[y * Row + x] = new Vector3(effectiveH / MathF.Max(relief, 1e-3f), point.Rain, point.Warmth);
        }

        var vertices = new GroundVertex[(Points + 1) * (Points + 1) + Points * 4];
        for (int y = 0; y <= Points; y++)
        for (int x = 0; x <= Points; x++)
        {
            int i = (y + 1) * Row + x + 1;
            var normal = Vector3.Normalize(Vector3.Cross(at[i + 1] - at[i - 1], at[i + Row] - at[i - Row]));
            vertices[y * (Points + 1) + x] = new GroundVertex { Position = at[i], Normal = normal, Climate = climate[i] };
        }
        // A curtain hangs from the edge, so no gap shows beside a coarser patch.
        Vector3 down = -Vector3.Normalize(middle.ToFloat()) * (float)Math.Max(spacing * 1.5, 1.0);
        for (int i = 0; i < Points * 4; i++)
        {
            var edge = vertices[Edge(i)];
            edge.Position += down;
            vertices[(Points + 1) * (Points + 1) + i] = edge;
        }
        return vertices;
    }

    /// <summary>A ball that holds all of a patch, from the patch's middle. Its hills may be much higher than it is wide, so its middle is up where they are.</summary>
    public static (Vector3 Middle, float Radius) Ball(ReadOnlySpan<GroundVertex> vertices)
    {
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (ref readonly var vertex in vertices) (low, high) = (Vector3.Min(low, vertex.Position), Vector3.Max(high, vertex.Position));
        var middle = (low + high) / 2f;
        float far = 0f;
        foreach (ref readonly var vertex in vertices) far = MathF.Max(far, Vector3.DistanceSquared(middle, vertex.Position));
        return (middle, MathF.Sqrt(far));
    }

    /// <summary>The points round the edge of a patch, counterclockwise.</summary>
    private static int Edge(int i)
    {
        int along = i % Points;
        var (x, y) = (i / Points) switch { 0 => (along, 0), 1 => (Points, along), 2 => (Points - along, Points), _ => (0, Points - along) };
        return y * (Points + 1) + x;
    }

    private static uint[] MakeIndices()
    {
        const int Row = Points + 1, First = Row * Row;
        var indices = new List<uint>();
        void Add(int a, int b, int c) { indices.Add((uint)a); indices.Add((uint)b); indices.Add((uint)c); }
        for (int y = 0; y < Points; y++)
        for (int x = 0; x < Points; x++)
        {
            int at = y * Row + x;
            Add(at, at + 1, at + Row);
            Add(at + 1, at + Row + 1, at + Row);
        }
        for (int i = 0; i < Points * 4; i++)
        {
            int next = (i + 1) % (Points * 4);
            Add(Edge(i), First + i, Edge(next));
            Add(Edge(next), First + i, First + next);
        }
        return indices.ToArray();
    }
}

using System.Numerics;

namespace Asswipe.Shared.Nature;

/// <param name="Wind">How much it sways with the whole plant, how much it flutters on its own, and how much light gets to it.</param>
public readonly record struct PlantVertex(Vector3 Position, Vector3 Normal, Vector2 UV, Vector3 Wind);

/// <summary>The triangles of one material of a plant.</summary>
public sealed class PlantMesh
{
    public readonly List<PlantVertex> Vertices = [];
    public readonly List<uint> Indices = [];

    /// <summary>A round stem along a line of points.</summary>
    /// <param name="around">How often the texture goes around it.</param>
    public void Tube(IReadOnlyList<Vector3> line, IReadOnlyList<float> radii, int sides, float around, Func<Vector3, float> sway)
    {
        if (line.Count < 2) return;
        uint start = (uint)Vertices.Count;
        var along = Direction(line, 0);
        var side = Across(along);
        float length = 0f, tile = around / (MathF.Tau * MathF.Max(0.001f, radii[0]));
        for (int i = 0; i < line.Count; i++)
        {
            // The ring turns along with the line, so that it doesn't twist.
            var next = Direction(line, i);
            side = Vector3.Normalize(Turned(side, along, next));
            along = next;
            var other = Vector3.Cross(along, side);
            if (i > 0) length += (line[i] - line[i - 1]).Length();
            for (int k = 0; k <= sides; k++)
            {
                var (sin, cos) = MathF.SinCos(MathF.Tau * k / sides);
                var out_ = side * cos + other * sin;
                Vertices.Add(new PlantVertex(line[i] + out_ * radii[i], out_, new Vector2(around * k / sides, length * tile), new Vector3(sway(line[i]), 0f, 1f)));
            }
        }
        uint ring = (uint)sides + 1;
        for (uint i = 0; i < line.Count - 1; i++)
            for (uint k = 0; k < sides; k++)
            {
                uint a = start + i * ring + k;
                Indices.AddRange([a, a + 1, a + ring + 1, a, a + ring + 1, a + ring]);
            }
        // The end is closed.
        uint last = start + (uint)(line.Count - 1) * ring, tip = (uint)Vertices.Count;
        Vertices.Add(new PlantVertex(line[^1] + along * radii[^1] * 0.5f, along, new Vector2(0.5f, length * tile), new Vector3(sway(line[^1]), 0f, 1f)));
        for (uint k = 0; k < sides; k++) Indices.AddRange([last + k, last + k + 1, tip]);
    }

    /// <summary>Sticks a leaf or petal on, bent along its length.</summary>
    /// <param name="along">Where it points from its foot.</param>
    /// <param name="face">What its upper side faces, square to <paramref name="along"/>.</param>
    /// <param name="bend">How far (radians) it has turned away from <paramref name="face"/> at its tip.</param>
    public void Stick(PlantPiece piece, Vector3 foot, Vector3 along, Vector3 face, float length, float width, float bend, float fold, float sway, float flutter)
    {
        int start = Vertices.Count;
        var side = Vector3.Cross(along, face);
        Span<Vector3> at = piece.Points.Length <= 512 ? stackalloc Vector3[piece.Points.Length] : new Vector3[piece.Points.Length];
        Span<Vector3> normals = piece.Points.Length <= 512 ? stackalloc Vector3[piece.Points.Length] : new Vector3[piece.Points.Length];
        normals.Clear();
        for (int i = 0; i < at.Length; i++)
        {
            var p = piece.Points[i];
            float turn = bend * p.Y;
            var (sin, cos) = MathF.SinCos(turn);
            var (on, down) = MathF.Abs(bend) < 0.01f ? (p.Y, 0f) : (sin / bend, (1f - cos) / bend);
            at[i] = foot + (along * on - face * down) * length + side * (p.X * width) + (face * cos + along * sin) * ((p.Z + fold * MathF.Abs(p.X)) * width);
        }
        for (int i = 0; i + 2 < piece.Triangles.Length; i += 3)
        {
            var (a, b, c) = (piece.Triangles[i], piece.Triangles[i + 1], piece.Triangles[i + 2]);
            var n = Vector3.Cross(at[b] - at[a], at[c] - at[a]);
            (normals[a], normals[b], normals[c]) = (normals[a] + n, normals[b] + n, normals[c] + n);
            Indices.AddRange([(uint)(start + a), (uint)(start + b), (uint)(start + c)]);
        }
        for (int i = 0; i < at.Length; i++)
        {
            var p = piece.Points[i];
            var n = normals[i].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[i]) : face;
            Vertices.Add(new PlantVertex(at[i], n, new Vector2(p.X + 0.5f, p.Y), new Vector3(sway, flutter * p.Y, 1f)));
        }
    }

    /// <summary>A ball.</summary>
    public void Ball(Vector3 middle, float radius, float sway)
    {
        const int Rows = 5, Around = 8;
        uint start = (uint)Vertices.Count;
        for (int i = 0; i <= Rows; i++)
            for (int k = 0; k <= Around; k++)
            {
                var (up, flat) = MathF.SinCos(MathF.PI * (i / (float)Rows - 0.5f));
                var (sin, cos) = MathF.SinCos(MathF.Tau * k / Around);
                var n = new Vector3(flat * cos, up, -flat * sin);
                Vertices.Add(new PlantVertex(middle + n * radius, n, new Vector2(k / (float)Around, i / (float)Rows), new Vector3(sway, 0f, 1f)));
            }
        for (uint i = 0; i < Rows; i++)
            for (uint k = 0; k < Around; k++)
            {
                uint a = start + i * (Around + 1) + k, b = a + Around + 1;
                Indices.AddRange([a, a + 1, b + 1, a, b + 1, b]);
            }
    }

    /// <summary>Some direction square to <paramref name="v"/>.</summary>
    public static Vector3 Across(Vector3 v) => Vector3.Normalize(Vector3.Cross(MathF.Abs(v.Y) > 0.9f ? Vector3.UnitZ : Vector3.UnitY, v));

    public static Vector3 Direction(IReadOnlyList<Vector3> line, int i)
    {
        var d = line[Math.Min(i + 1, line.Count - 1)] - line[Math.Max(i - 1, 0)];
        return d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : Vector3.UnitY;
    }

    private static Vector3 Turned(Vector3 v, Vector3 from, Vector3 to)
    {
        v -= to * Vector3.Dot(v, to);
        return v.LengthSquared() > 1e-8f ? v : Across(to);
    }
}

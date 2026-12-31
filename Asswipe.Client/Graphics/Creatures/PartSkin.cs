using System.Numerics;
using Asswipe.Client.Graphics.Buffers;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>
/// The skin of a body part while it is worked on. Points in one place are one point here, whatever UV seams run through it,
/// so it is known where the skin goes on and where it ends.
/// </summary>
public sealed class PartSkin
{
    /// <summary>Points nearer together (m) than this are the same.</summary>
    private const float Same = 1e-5f;

    public readonly List<Vector3> Points = new();
    public readonly List<BoneShares> Bones = new();
    public readonly List<PartCorner> Corners = new();

    public static PartSkin From(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices, int area)
    {
        var skin = new PartSkin();
        var known = new Dictionary<(long, long, long), int>();
        var at = new int[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            var p = vertices[i].Position;
            var key = ((long)MathF.Round(p.X / Same), (long)MathF.Round(p.Y / Same), (long)MathF.Round(p.Z / Same));
            if (!known.TryGetValue(key, out at[i])) known[key] = at[i] = skin.Add(p, new BoneShares(vertices[i].BoneIndices, vertices[i].BoneWeights));
        }
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            var (a, b, c) = (Corner(vertices, indices[i]), Corner(vertices, indices[i + 1]), Corner(vertices, indices[i + 2]));
            if (a.Point != b.Point && b.Point != c.Point && c.Point != a.Point) skin.Add(a, b, c);
        }
        return skin;

        PartCorner Corner(ReadOnlySpan<Vertex> all, uint i)
        {
            ref readonly var v = ref all[(int)i];
            return new PartCorner(at[i], v.Normal, v.UV0, v.UV1, v.UV2, area);
        }
    }

    public int Add(Vector3 point, BoneShares bones)
    {
        Points.Add(point);
        Bones.Add(bones);
        return Points.Count - 1;
    }

    public void Add(PartCorner a, PartCorner b, PartCorner c)
    {
        Corners.Add(a);
        Corners.Add(b);
        Corners.Add(c);
    }

    /// <summary>The edges that have skin on one side only, as rings that go the way their triangles do.</summary>
    public List<List<int>> Rings()
    {
        var edges = new HashSet<(int, int)>();
        for (int i = 0; i < Corners.Count; i += 3)
            for (int k = 0; k < 3; k++) edges.Add((Corners[i + k].Point, Corners[i + (k + 1) % 3].Point));
        var next = new Dictionary<int, int>();
        foreach (var (from, to) in edges) if (!edges.Contains((to, from))) next[from] = to;

        var rings = new List<List<int>>();
        while (next.Count > 0)
        {
            var ring = new List<int>();
            int at = next.Keys.Min();
            while (next.Remove(at, out int to))
            {
                ring.Add(at);
                at = to;
            }
            rings.Add(ring);
        }
        return rings;
    }

    /// <summary>Adds a skin whose edge lies on the edge of this one, as one skin. False: no two edges lie on each other.</summary>
    public bool Sew(PartSkin other)
    {
        const float near = 1e-4f;
        var edge = Rings().SelectMany(r => r).ToList();
        var at = new int[other.Points.Count];
        Array.Fill(at, -1);
        bool sewn = false;
        foreach (int p in other.Rings().SelectMany(r => r))
        {
            int same = edge.FindIndex(e => Vector3.DistanceSquared(Points[e], other.Points[p]) < near * near);
            if (same < 0) continue;
            at[p] = edge[same];
            sewn = true;
        }
        if (!sewn) return false;
        for (int i = 0; i < at.Length; i++) if (at[i] < 0) at[i] = Add(other.Points[i], other.Bones[i]);
        foreach (var c in other.Corners) Corners.Add(c with { Point = at[c.Point] });
        return true;
    }

    /// <summary>The skin with every hole closed by a flat lid, to measure distances to.</summary>
    public (PartSurface Surface, Func<int, (int A, int B, int C)> Corner) Closed(out List<BoneShares> bones)
    {
        var points = new List<Vector3>(Points);
        var corners = Corners.Select(c => c.Point).ToList();
        bones = new List<BoneShares>(Bones);
        foreach (var ring in Rings())
        {
            var middle = Vector3.Zero;
            foreach (int p in ring) middle += Points[p] / ring.Count;
            points.Add(middle);
            bones.Add(Bones[ring[0]]);
            for (int i = 0; i < ring.Count; i++) corners.AddRange([ring[(i + 1) % ring.Count], ring[i], points.Count - 1]);
        }
        return (new PartSurface(points, corners), t => (corners[t * 3], corners[t * 3 + 1], corners[t * 3 + 2]));
    }
}

using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>Whatever a strap, a collar or a panel lies on: the body, and the cloth of the same garment that is under it.</summary>
public sealed class ClothSurface
{
    private const float Step = 0.02f;

    private readonly List<(SkinPoint A, SkinPoint B, SkinPoint C, float Free)> _triangles = new();
    private readonly Dictionary<int, List<int>> _heights = new();
    private readonly int _cloth;
    private readonly float _lift;

    /// <summary>The last place that was found is bare skin, though there is cloth elsewhere.</summary>
    public bool Bare { get; private set; }

    /// <param name="lift">How far whatever lies straight on the skin stays off it.</param>
    public ClothSurface(ClothBody body, IEnumerable<MeshData> cloth, float lift)
    {
        _lift = lift;
        foreach (var (a, b, c) in body.Triangles) Add(body.Points[a], body.Points[b], body.Points[c], 0f);
        _cloth = _triangles.Count;
        foreach (var mesh in cloth)
        {
            var points = mesh.Vertices.Select(v => body.PointOf(v)).ToArray();
            for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                uint a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                // The lining is never lain on.
                if (mesh.Vertices[a].Color.W < 0f) continue;
                Add(points[a], points[b], points[c], mesh.Vertices[a].Color.W);
            }
        }
    }

    private void Add(in SkinPoint a, in SkinPoint b, in SkinPoint c, float free)
    {
        float low = MathF.Min(a.At.Y, MathF.Min(b.At.Y, c.At.Y)), high = MathF.Max(a.At.Y, MathF.Max(b.At.Y, c.At.Y));
        for (int at = Cell(low); at <= Cell(high); at++)
        {
            if (!_heights.TryGetValue(at, out var list)) _heights[at] = list = new();
            list.Add(_triangles.Count);
        }
        _triangles.Add((a, b, c, free));
    }

    private static int Cell(float y) => (int)MathF.Floor(y / Step);

    /// <summary>The first place that a line comes to, from outside. The arms are only met by who asks for them.</summary>
    /// <param name="found">The place that something can lie on, which way is out there, and what moves it.</param>
    /// <param name="free">How much it flutters.</param>
    /// <param name="head">If the head can be in the way.</param>
    public bool Cast(Vector3 from, Vector3 way, float reach, Limb? arm, out SkinPoint found, out float free, bool head = true)
    {
        (found, free) = (default, 0f);
        float best = reach;
        bool any = false, skin = false;
        var end = from + way * reach;
        HashSet<int>? seen = Cell(from.Y) == Cell(end.Y) ? null : new();
        for (int cell = Cell(MathF.Min(from.Y, end.Y)); cell <= Cell(MathF.Max(from.Y, end.Y)); cell++)
        {
            if (!_heights.TryGetValue(cell, out var list)) continue;
            foreach (int i in list)
            {
                if (seen != null && !seen.Add(i)) continue;
                var (a, b, c, flutters) = _triangles[i];
                float share = arm switch { Limb.LeftArm => a.LeftArm, Limb.RightArm => a.RightArm, _ => 1f - a.Arm };
                if (share < 0.5f || !head && a.Head > 0.6f) continue;
                Vector3 ab = b.At - a.At, ac = c.At - a.At;
                var p = Vector3.Cross(way, ac);
                float det = Vector3.Dot(ab, p);
                // Only from outside.
                if (det < 1e-12f) continue;
                var to = from - a.At;
                float u = Vector3.Dot(to, p) / det;
                if (u is < 0f or > 1f) continue;
                var q = Vector3.Cross(to, ab);
                float v = Vector3.Dot(way, q) / det;
                if (v < 0f || u + v > 1f) continue;
                float t = Vector3.Dot(ac, q) / det - (i < _cloth ? _lift : 0f);
                if (t < 0f || t >= best) continue;
                (best, any, skin, free) = (t, true, i < _cloth, flutters);
                float w = 1f - u - v;
                found = SkinPoint.Between(SkinPoint.Between(a, b, w + u > 1e-5f ? u / (w + u) : 0f), c, v);
            }
        }
        Bare = any && skin && _cloth < _triangles.Count;
        if (any) found = found with { At = from + way * best };
        return any;
    }

    /// <summary>Where the cloth, without its sleeves, crosses a height.</summary>
    public List<SkinPoint> Slice(float height)
    {
        var points = new List<SkinPoint>();
        foreach (int i in _heights.GetValueOrDefault(Cell(height)) ?? [])
        {
            if (i < _cloth) continue;
            var (a, b, c, _) = _triangles[i];
            foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) })
                if (p.At.Y > height != q.At.Y > height && p.Arm < 0.3f && q.Arm < 0.3f) points.Add(SkinPoint.Between(p, q, (height - p.At.Y) / (q.At.Y - p.At.Y)));
        }
        return points;
    }
}

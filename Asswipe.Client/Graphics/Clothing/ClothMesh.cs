using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>
/// Makes the mesh of a soft part (<see cref="SoftPart"/>). It cuts the skin where the cloth ends, lifts the piece off the body, widens it, lets it hang
/// where the body stops, and turns the edges in. It keeps the bones and weights of the skin under it, so it bends as the body does.
/// </summary>
public sealed class ClothMesh
{
    private const float RowHeight = 0.04f;

    private readonly ClothBody _body;
    private readonly SoftPart _part;
    private readonly ClothCut _cut;
    private readonly float _lift;

    private readonly List<SkinPoint> _skin = new();
    private readonly List<Vector3> _at = new();
    private readonly List<ClothEdge> _edges = new();
    /// <summary>How far each point is from an open edge.</summary>
    private readonly List<float> _inside = new();
    private readonly List<(int A, int B, int C)> _triangles = new();

    private ClothMesh(ClothBody body, SoftPart part, int layer)
    {
        (_body, _part, _cut) = (body, part, new ClothCut(body, part));
        _lift = body.Fit.SkinGap + MathF.Max(0, layer) * body.Fit.LayerGap;
    }

    /// <returns>A mesh without triangles if the part covers nothing.</returns>
    public static MeshData Build(ClothBody body, SoftPart part, int layer)
    {
        if (part.Kind == SoftKind.Belt) return ClothBelt.Build(body, part, layer);
        if (part.Kind is SoftKind.Scabbard or SoftKind.Holster) return ClothScabbard.Build(body, part, layer);
        var cloth = new ClothMesh(body, part, layer);
        cloth.Cut();
        cloth.LiftOff();
        cloth.Hang();
        return cloth.Finish();
    }

    /// <summary>The cloth lying flat on the ground, face up.</summary>
    public static MeshData Folded(ClothBody body, MeshData worn)
    {
        if (worn.Vertices.Length == 0) return worn;
        var vertices = worn.Vertices.ToArray();
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (var v in vertices) (low, high) = (Vector3.Min(low, v.Position), Vector3.Max(high, v.Position));
        float middle = (low.Y + high.Y) * 0.5f, flat = body.Fit.FoldedDepth;
        for (int i = 0; i < vertices.Length; i++)
        {
            var (p, n) = (vertices[i].Position, vertices[i].Normal);
            vertices[i].Position = new Vector3(p.X, (p.Z - low.Z) * flat, middle - p.Y);
            var fn = new Vector3(n.X * flat, n.Z, -n.Y * flat);
            vertices[i].Normal = fn.LengthSquared() > 1e-12f ? Vector3.Normalize(fn) : Vector3.UnitY;
            (vertices[i].BoneIndices, vertices[i].BoneWeights) = (default, default);
        }
        return new MeshData(vertices, worn.Indices, null);
    }

    private int Add(in SkinPoint skin, float inside, ClothEdge edge)
    {
        _skin.Add(skin);
        _at.Add(skin.At);
        _inside.Add(inside);
        _edges.Add(edge);
        return _skin.Count - 1;
    }

    // =====================================================================================================
    // Cutting
    // =====================================================================================================

    private void Cut()
    {
        var inside = new float[_body.Points.Count];
        var edge = new ClothEdge[inside.Length];
        for (int i = 0; i < inside.Length; i++)
        {
            inside[i] = _cut.Inside(_body.Points[i], out edge[i]);
            // A point that is as good as on the line is on it, so that no slivers are cut off.
            if (MathF.Abs(inside[i]) < _body.Fit.Grain * 0.08f) inside[i] = 0f;
        }

        var kept = new Dictionary<int, int>();
        var crossed = new Dictionary<(int, int), int>();
        Span<int> corners = stackalloc int[3];
        Span<int> shape = stackalloc int[4];
        foreach (var (a, b, c) in _body.Triangles)
        {
            if (inside[a] <= 0f && inside[b] <= 0f && inside[c] <= 0f) continue;
            (corners[0], corners[1], corners[2]) = (a, b, c);
            int count = 0;
            for (int k = 0; k < 3; k++)
            {
                int p = corners[k], q = corners[(k + 1) % 3];
                if (inside[p] >= 0f) shape[count++] = Keep(p);
                if (inside[p] > 0f && inside[q] < 0f || inside[p] < 0f && inside[q] > 0f) shape[count++] = Cross(p, q);
            }
            for (int k = 1; k + 1 < count; k++) _triangles.Add((shape[0], shape[k], shape[k + 1]));
        }

        int Keep(int i) => kept.TryGetValue(i, out int at) ? at : kept[i] = Add(_body.Points[i], inside[i], inside[i] == 0f ? edge[i] : ClothEdge.None);

        int Cross(int p, int q)
        {
            if (inside[p] < 0f) (p, q) = (q, p);
            if (crossed.TryGetValue((p, q), out int at)) return at;
            float t = inside[p] / (inside[p] - inside[q]);
            return crossed[(p, q)] = Add(SkinPoint.Between(_body.Points[p], _body.Points[q], t), 0f, edge[q]);
        }
    }

    // =====================================================================================================
    // Shaping
    // =====================================================================================================

    private void LiftOff()
    {
        float off = _lift + _part.Thickness;
        int passes = (int)MathF.Round(Math.Clamp(_part.Smooth, 0f, 1f) * 24f);
        var around = passes > 0 ? Neighbors() : [];
        // Out of a fold, such as behind an ear, is not out of the fold but away from the body.
        for (int pass = 0; pass < passes / 2; pass++)
        {
            var even = new Vector3[_skin.Count];
            for (int i = 0; i < even.Length; i++) even[i] = around[i].Aggregate(_skin[i].Out, (sum, n) => sum + _skin[n].Out);
            for (int i = 0; i < even.Length; i++)
                if (even[i].LengthSquared() > 1e-4f) _skin[i] = _skin[i] with { Out = Vector3.Normalize(even[i]) };
        }
        for (int i = 0; i < _at.Count; i++) _at[i] = _skin[i].At + _skin[i].Out * (off + _part.Loose);

        // Across hollows. An edge is only drawn along itself, or it would crawl up the limb.
        if (passes > 0)
        {
            var next = new Vector3[_at.Count];
            for (int pass = 0; pass < passes; pass++)
            {
                for (int i = 0; i < next.Length; i++)
                {
                    var sum = Vector3.Zero;
                    foreach (int n in around[i]) sum += _at[n];
                    next[i] = around[i].Count == 0 ? _at[i] : Vector3.Lerp(_at[i], sum / around[i].Count, 0.5f);
                    // Drawing tight also pulls it in. It comes back out to where it was asked to be.
                    float short_ = off - Vector3.Dot(next[i] - _skin[i].At, _skin[i].Out);
                    if (short_ > 0f) next[i] += _skin[i].Out * short_;
                }
                for (int i = 0; i < next.Length; i++) _at[i] = next[i];
            }
        }
        for (int i = 0; i < _at.Count; i++) _at[i] += _cut.Flare(_body.LimbAt(_skin[i]), _skin[i].At);
    }

    private List<int>[] Neighbors()
    {
        var around = new List<int>[_at.Count];
        for (int i = 0; i < around.Length; i++) around[i] = new List<int>(6);
        var open = OpenEdges();
        var rim = open.SelectMany(e => new[] { e.A, e.B }).ToHashSet();
        foreach (var (a, b, c) in _triangles)
            foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) })
            {
                if (!rim.Contains(p) && !around[p].Contains(q)) around[p].Add(q);
                if (!rim.Contains(q) && !around[q].Contains(p)) around[q].Add(p);
            }
        foreach (var (a, b) in open)
        {
            around[a].Add(b);
            around[b].Add(a);
        }
        return around;
    }

    /// <summary>The edges that only one triangle has, in the direction that it has them.</summary>
    private List<(int A, int B)> OpenEdges()
    {
        var edges = new HashSet<(int, int)>();
        foreach (var (a, b, c) in _triangles) { edges.Add((a, b)); edges.Add((b, c)); edges.Add((c, a)); }
        return edges.Where(e => !edges.Contains((e.Item2, e.Item1))).ToList();
    }

    /// <summary>Lets the hem down to where it was asked to end, if the body doesn't go that far in one piece.</summary>
    private void Hang()
    {
        float drop = _cut.Bottom - _cut.End;
        if (drop < 0.01f || _part.Kind is SoftKind.Coif) return;
        var hem = OpenEdges().Where(e => _edges[e.A] == ClothEdge.Hem && _edges[e.B] == ClothEdge.Hem).ToList();
        int rows = Math.Max(1, (int)MathF.Ceiling(drop / RowHeight));
        bool skirt = _part.Kind == SoftKind.Shirt;
        var above = hem.SelectMany(e => new[] { e.A, e.B }).Distinct().ToDictionary(i => i, i => i);
        var first = above.Keys.ToList();
        for (int i = 0; i < _inside.Count; i++) _inside[i] += drop;
        for (int row = 1; row <= rows; row++)
        {
            float down = drop * row / rows;
            var below = new Dictionary<int, int>(above.Count);
            foreach (int i in first)
            {
                var top = _skin[i];
                var limb = _body.LimbAt(top);
                var pull = skirt ? Swing(top, MathF.Min(0.85f, down / 0.3f)) : top.Pull;
                int at = Add(top with { At = top.At - Vector3.UnitY * down, Pull = pull }, drop - down, row == rows ? ClothEdge.Hem : ClothEdge.None);
                _at[at] = _at[i] - Vector3.UnitY * down + _cut.Flare(limb, top.At - Vector3.UnitY * down) - _cut.Flare(limb, top.At);
                below[i] = at;
            }
            foreach (var (a, b) in hem)
            {
                _triangles.Add((above[b], above[a], below[a]));
                _triangles.Add((above[b], below[a], below[b]));
            }
            above = below;
        }
        foreach (int i in first) _edges[i] = ClothEdge.None;
    }

    /// <summary>A skirt goes with the thighs, and in the middle with both.</summary>
    private Pull Swing(in SkinPoint p, float share)
    {
        uint left = _body.Bones.BoneInfo[_body.Fit.LeftLeg[0]].Index, right = _body.Bones.BoneInfo[_body.Fit.RightLeg[0]].Index;
        float side = _body.Joints[Limb.LeftLeg][0].X - _body.Middle.X;
        float t = MathF.Abs(side) > 1e-5f ? Math.Clamp((p.At.X - _body.Middle.X) / (side * 2f) + 0.5f, 0f, 1f) : 0.5f;
        t = t * t * (3f - 2f * t);
        return Pull.Between(p.Pull, new Pull(new(left, right, 0, 0), new Vector4(t, 1f - t, 0f, 0f)), share);
    }

    // =====================================================================================================
    // Writing
    // =====================================================================================================

    private MeshData Finish()
    {
        var open = OpenEdges();
        var normals = ClothBody.Normals(_at, _triangles);
        var write = new ClothWriter(_body, _part);

        float maxY = float.MinValue, minY = float.MaxValue;
        for (int i = 0; i < _at.Count; i++)
        {
            if (_at[i].Y > maxY) maxY = _at[i].Y;
            if (_at[i].Y < minY) minY = _at[i].Y;
        }
        float ySpan = MathF.Max(0.15f, maxY - minY);
        float looseBoost = Math.Clamp(_part.Loose / 0.025f, 0f, 1f);

        foreach (var (a, b, c) in _triangles)
        {
            write.Triangle(Corner(a, 0f, false), Corner(b, 0f, false), Corner(c, 0f, false));
            if (MathF.Min(_inside[a], MathF.Min(_inside[b], _inside[c])) < _body.Fit.LiningDepth)
                write.Triangle(Corner(a, _part.Thickness, true), Corner(c, _part.Thickness, true), Corner(b, _part.Thickness, true));
        }
        foreach (var (a, b) in open)
        {
            // The edge faces away from the cloth: across both the way along it and the way out.
            var away = Vector3.Cross(_at[b] - _at[a], normals[a] + normals[b]);
            away = away.LengthSquared() > 1e-14f ? Vector3.Normalize(away) : -Vector3.UnitY;
            var (pa, pb) = (Corner(a, 0f, false) with { Out = away }, Corner(b, 0f, false) with { Out = away });
            var (qa, qb) = (Corner(a, _part.Thickness, false) with { Out = away }, Corner(b, _part.Thickness, false) with { Out = away });
            write.Triangle(pb, pa, qa);
            write.Triangle(pb, qa, qb);
        }
        return write.Done();

        ClothWriter.Corner Corner(int i, float deep, bool lining)
        {
            // Pin top seams/shoulders/waistband (near maxY) and ramp mobility smoothly toward open hems, flared cuffs,
            // hanging skirts, and coif mantles so vertex wind/sag looks alive without detaching seams or clipping!
            float fromTop = Math.Clamp((maxY - _at[i].Y) / MathF.Min(0.28f, ySpan * 0.45f), 0f, 1f);
            float edgeFree = 1f - Math.Clamp(_inside[i] / 0.24f, 0f, 1f);
            float hangFree = _at[i].Y < _cut.Bottom ? Math.Clamp((_cut.Bottom - _at[i].Y) / 0.28f, 0f, 1f) : 0f;
            float baseRipple = 0.05f + 0.14f * looseBoost;
            float mob = Math.Clamp(fromTop * MathF.Max(baseRipple, MathF.Max(edgeFree * edgeFree * 0.85f, hangFree * 0.95f)), 0f, 1f);
            // Negative sign on inner lining tells gbuffer.vert to flip back to the outward body normal so outer & inner
            // cloth layers move in 100% lockstep and clamp strictly outward (zero body clipping!).
            return new(_at[i] - normals[i] * deep, lining ? -normals[i] : normals[i], _skin[i], lining ? -mob : mob);
        }
    }
}

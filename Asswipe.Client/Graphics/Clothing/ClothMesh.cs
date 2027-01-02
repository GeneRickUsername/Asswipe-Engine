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
    /// <param name="under">What straps, collars and panels lie on. Without it they lie on the skin.</param>
    public static MeshData Build(ClothBody body, SoftPart part, int layer, ClothSurface? under = null)
    {
        float lift = body.Fit.SkinGap + MathF.Max(0, layer) * body.Fit.LayerGap;
        switch (part.Kind)
        {
            case SoftKind.Belt: return ClothBelt.Build(body, part, layer, under);
            case SoftKind.Helmet: return new ClothHelmet(body, part, lift).Build();
            case SoftKind.Crest: return ClothCrest.Build(body, part, under ?? new ClothSurface(body, [], lift));
            case SoftKind.Collar: return ClothCollar.Build(body, part, under ?? new ClothSurface(body, [], lift));
            case SoftKind.Panel: return ClothPanel.Build(body, part, under ?? new ClothSurface(body, [], lift));
            case SoftKind.Mask: return ClothMask.Build(body, part, under ?? new ClothSurface(body, [], lift));
            case SoftKind.Shoe: return ClothShoe.Build(body, part, under);
            case SoftKind.Band: return ClothBand.Build(body, part, under ?? new ClothSurface(body, [], lift));
            case SoftKind.Cape: return ClothCape.Build(body, part, under ?? new ClothSurface(body, [], lift));
            case SoftKind.Bandolier: return ClothBandolier.Build(body, part, under ?? new ClothSurface(body, [], lift));
        }
        if (part.Kind is SoftKind.Scabbard or SoftKind.Holster) return ClothScabbard.Build(body, part, layer);
        var cloth = new ClothMesh(body, part, layer);
        cloth.Cut();
        cloth.LiftOff();
        cloth.Hang();
        // A shirt that isn't tucked in hangs over the trousers.
        if (under != null && part.Kind != SoftKind.Pants) cloth.Clear(under);
        return cloth.Finish();
    }

    /// <summary>The cloth lying flat on the ground, face up. What is stiff stands there as it is.</summary>
    /// <param name="stands">The place on the body that is put on the ground, for what is stiff.</param>
    public static MeshData Folded(ClothBody body, MeshData worn, Vector3? stands = null)
    {
        if (worn.Vertices.Length == 0) return worn;
        if (stands is { } ground)
        {
            return new MeshData(worn.Vertices.Select(v => v with { Position = v.Position - ground, BoneIndices = default, BoneWeights = default }).ToArray(), worn.Indices, null);
        }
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
        for (int i = 0; i < _at.Count; i++) _at[i] = _skin[i].At + _skin[i].Out * (off + _part.Loose * (1f - _part.Cinch * Waisted(_skin[i])));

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

    /// <summary>Goes over what is worn under it, such as a tie or a belt. The push spreads around, so that the edge of that doesn't show.</summary>
    private void Clear(ClothSurface under)
    {
        const float far = 0.08f;
        var push = new float[_at.Count];
        for (int i = 0; i < push.Length; i++)
        {
            var (skin, limb) = (_skin[i], _body.LimbAt(_skin[i]));
            if (skin.Out.Y < -0.7f) continue;
            if (under.Cast(_at[i] + skin.Out * far, -skin.Out, far + _part.Thickness, limb is Limb.LeftArm or Limb.RightArm ? limb : null, out var on, out _))
                push[i] = MathF.Max(0f, Vector3.Dot(on.At - _at[i], skin.Out) + _part.Thickness + _body.Fit.SkinGap);
            // Without sleeves, it isn't spread open by the sleeves of a shirt.
            if (_part.Armhole > 0f) push[i] *= Math.Clamp(1f - skin.Arm * 4f, 0f, 1f);
        }
        var around = Neighbors();
        for (int pass = 0; pass < 3; pass++)
        {
            var next = (float[])push.Clone();
            for (int i = 0; i < push.Length; i++)
                foreach (int n in around[i]) next[i] = MathF.Max(next[i], push[n] * 0.9f);
            push = next;
        }
        for (int i = 0; i < push.Length; i++) _at[i] += _skin[i].Out * push[i];
    }

    /// <summary>1 at the waist, and less above and below it.</summary>
    private float Waisted(in SkinPoint p)
    {
        float off = (p.At.Y - _body.Waist) / 0.1f;
        return MathF.Exp(-off * off) * Math.Clamp(1f - p.Arm * 4f, 0f, 1f);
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
        // A skirt doesn't go in between the legs: farther down it is as round as the hips.
        var hull = skirt ? ClothBelt.Hull(first.Select(i => new Vector2(_at[i].X, _at[i].Z)).ToList()) : [];
        var middle = hull.Count > 2 ? new Vector2(hull.Average(p => p.X), hull.Average(p => p.Y)) : default;
        var round = first.ToDictionary(i => i, i =>
        {
            var away = new Vector2(_at[i].X, _at[i].Z) - middle;
            float far = away.Length();
            if (hull.Count < 3 || far < 1e-4f) return Vector3.Zero;
            away /= far;
            return new Vector3(away.X, 0f, away.Y) * MathF.Max(0f, ClothCollar.Reach(hull, middle, away) - far);
        });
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
                // What came from between the legs faces down, and was lifted off that way. It hangs as far as the rest.
                float sunk = skirt ? MathF.Min(0f, _at[i].Y - top.At.Y) : 0f;
                _at[at] = _at[i] - Vector3.UnitY * (down + sunk) + _cut.Flare(limb, top.At - Vector3.UnitY * down) - _cut.Flare(limb, top.At) + round[i] * MathF.Min(1f, down / MathF.Min(0.15f, drop * 0.5f));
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
            // A belt holds it, and plates don't flutter.
            mob *= 1f - _part.Cinch * Waisted(_skin[i]);
            mob *= 1f - Math.Clamp(_part.Stiff, 0f, 1f);
            // Negative sign on inner lining tells gbuffer.vert to flip back to the outward body normal so outer & inner
            // cloth layers move in 100% lockstep and clamp strictly outward (zero body clipping!).
            return new(_at[i] - normals[i] * deep, lining ? -normals[i] : normals[i], _skin[i], lining ? -mob : mob);
        }
    }
}

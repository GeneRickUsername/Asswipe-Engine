using System.Numerics;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>
/// Joins the skins of two body parts that are in each other into one without a gap.
/// <list type="number">
/// <item>Cut: the skin of each part goes where the other part is, and a little around it.</item>
/// <item>Stitch: a band of new skin goes from one cut to the other.</item>
/// <item>Blend: skin near the join goes onto one smooth shape made of both parts, where the crease is rounded.</item>
/// <item>Bones: skin near the join follows the bones of both.</item>
/// </list>
/// </summary>
public sealed class PartJoin
{
    /// <summary>How far from the other part the cut is, as a share of the blend, and at least (m).</summary>
    private const float CutShare = 0.35f, LeastCut = 0.003f;
    /// <summary>A join without any blend still gets a crease this wide (m). In a sharper one the triangles fold over.</summary>
    private const float LeastBlend = 0.005f;
    private const int MostRows = 8, Rounds = 10, Settling = 4;

    private readonly PartSkin _body, _part;
    private readonly PartSurface _bodyShape, _partShape;
    private readonly Func<int, (int A, int B, int C)> _bodyCorner, _partCorner;
    private readonly List<BoneShares> _bodyBones, _partBones;
    private readonly float _blend;

    private PartJoin(PartSkin body, PartSkin part, float blend)
    {
        (_body, _part, _blend) = (body, part, MathF.Max(blend, LeastBlend));
        (_bodyShape, _bodyCorner) = body.Closed(out _bodyBones);
        (_partShape, _partCorner) = part.Closed(out _partBones);
    }

    /// <summary>Puts <paramref name="part"/> on <paramref name="body"/>. The new skin between them gets UVs in metres, in an area of its own.</summary>
    /// <exception cref="InvalidOperationException">They don't meet in one ring.</exception>
    public static PartSkin Join(PartSkin body, PartSkin part, float blend, int bandArea) => new PartJoin(body, part, blend).Run(bandArea);

    /// <summary>The smooth shape of two parts at distances <paramref name="a"/> and <paramref name="b"/>: 0 on its skin.</summary>
    public static float Smooth(float a, float b, float blend)
    {
        float h = Near(a, b, blend);
        return MathF.Min(a, b) - h * h * blend * 0.25f;
    }

    /// <summary>1 where both parts are as far, 0 where the blend ends.</summary>
    private static float Near(float a, float b, float blend) => MathF.Max(blend - MathF.Abs(a - b), 0f) / blend;

    private PartSkin Run(int bandArea)
    {
        float cut = MathF.Max(_blend * CutShare, LeastCut);
        var body = Cut(_body, _partShape, cut, out var bodyRing, "body");
        var part = Cut(_part, _bodyShape, cut, out var partRing, "part");

        var joined = body;
        int shift = joined.Points.Count;
        for (int i = 0; i < part.Points.Count; i++) joined.Add(part.Points[i], part.Bones[i]);
        foreach (var c in part.Corners) joined.Corners.Add(c with { Point = c.Point + shift });
        for (int i = 0; i < partRing.Count; i++) partRing[i] += shift;

        int firstNew = joined.Points.Count;
        Stitch(joined, partRing, bodyRing, bandArea);
        Blend(joined, firstNew, partRing, bodyRing);
        return joined;
    }

    // ------------------------------------------------------------------ cut

    /// <summary>What is left of a skin farther than <paramref name="cut"/> from the other part, and the ring where it was cut.</summary>
    private static PartSkin Cut(PartSkin skin, PartSurface other, float cut, out List<int> ring, string name)
    {
        var away = new float[skin.Points.Count];
        for (int i = 0; i < away.Length; i++)
        {
            float d = other.Distance(skin.Points[i]).Distance - cut;
            // A point right on the cut would leave a triangle without any size.
            away[i] = MathF.Abs(d) < 1e-5f ? 1e-5f : d;
        }

        var left = new PartSkin();
        var kept = new Dictionary<int, int>();
        var made = new Dictionary<(int, int), int>();
        var onCut = new HashSet<int>();
        Span<PartCorner> shape = stackalloc PartCorner[4];
        for (int i = 0; i < skin.Corners.Count; i += 3)
        {
            int count = 0;
            for (int k = 0; k < 3; k++)
            {
                var (corner, next) = (skin.Corners[i + k], skin.Corners[i + (k + 1) % 3]);
                bool stays = away[corner.Point] > 0f;
                if (stays) shape[count++] = corner with { Point = Keep(corner.Point) };
                if (stays != away[next.Point] > 0f) shape[count++] = Split(corner, next);
            }
            for (int k = 2; k < count; k++) left.Add(shape[0], shape[k - 1], shape[k]);
        }
        if (onCut.Count == 0) throw new InvalidOperationException($"The {name} doesn't reach the other one.");

        left = Largest(left, onCut, out var moved);
        var cuts = left.Rings().Where(r => r.Any(p => moved.Contains(p))).ToList();
        if (cuts.Count != 1) throw new InvalidOperationException($"The {name} is cut in {cuts.Count} places instead of one.");
        ring = cuts[0];
        return left;

        int Keep(int p)
        {
            if (!kept.TryGetValue(p, out int at)) kept[p] = at = left.Add(skin.Points[p], skin.Bones[p]);
            return at;
        }

        PartCorner Split(PartCorner a, PartCorner b)
        {
            float t = away[a.Point] / (away[a.Point] - away[b.Point]);
            var key = a.Point < b.Point ? (a.Point, b.Point) : (b.Point, a.Point);
            if (!made.TryGetValue(key, out int at))
            {
                var bones = BoneShares.Mix([(skin.Bones[a.Point], 1f - t), (skin.Bones[b.Point], t)]);
                made[key] = at = left.Add(Vector3.Lerp(skin.Points[a.Point], skin.Points[b.Point], t), bones);
                onCut.Add(at);
            }
            return PartCorner.Between(a, b, t, at);
        }
    }

    /// <summary>Drops what the cut separated, such as the root inside the body. Pieces it didn't touch, such as eyes, stay.</summary>
    private static PartSkin Largest(PartSkin skin, HashSet<int> onCut, out HashSet<int> stillOnCut)
    {
        var group = Enumerable.Range(0, skin.Points.Count).ToArray();
        int Root(int p)
        {
            while (group[p] != p) p = group[p] = group[group[p]];
            return p;
        }
        for (int i = 0; i < skin.Corners.Count; i += 3)
        {
            group[Root(skin.Corners[i].Point)] = Root(skin.Corners[i + 1].Point);
            group[Root(skin.Corners[i + 1].Point)] = Root(skin.Corners[i + 2].Point);
        }
        var sizes = new Dictionary<int, float>();
        for (int i = 0; i < skin.Corners.Count; i += 3)
        {
            Vector3 a = skin.Points[skin.Corners[i].Point], b = skin.Points[skin.Corners[i + 1].Point], c = skin.Points[skin.Corners[i + 2].Point];
            int root = Root(skin.Corners[i].Point);
            sizes[root] = sizes.GetValueOrDefault(root) + Vector3.Cross(b - a, c - a).Length();
        }
        var touched = onCut.Select(Root).ToHashSet();
        int most = touched.Where(sizes.ContainsKey).MaxBy(r => sizes[r]);

        var left = new PartSkin();
        var moved = new Dictionary<int, int>();
        stillOnCut = new HashSet<int>();
        for (int i = 0; i < skin.Corners.Count; i += 3)
        {
            int root = Root(skin.Corners[i].Point);
            if (root != most && touched.Contains(root)) continue;
            left.Add(Move(skin.Corners[i]), Move(skin.Corners[i + 1]), Move(skin.Corners[i + 2]));
        }
        foreach (int p in onCut) if (moved.TryGetValue(p, out int at)) stillOnCut.Add(at);
        return left;

        PartCorner Move(PartCorner c)
        {
            if (!moved.TryGetValue(c.Point, out int at)) moved[c.Point] = at = left.Add(skin.Points[c.Point], skin.Bones[c.Point]);
            return c with { Point = at };
        }
    }

    // ------------------------------------------------------------------ stitch

    /// <summary>Fills the gap between two rings with rows of new skin.</summary>
    private static void Stitch(PartSkin skin, List<int> partRing, List<int> bodyRing, int area)
    {
        // The two go around the gap in opposite ways, since each has its skin on the other side of it.
        var across = Enumerable.Reverse(bodyRing).ToList();
        across = Turned(skin, partRing, across);
        var (partAt, partLength) = Along(skin, partRing);
        var (bodyAt, bodyLength) = Along(skin, across);

        int around = Math.Max(partRing.Count, across.Count);
        float width = 0f;
        for (int i = 0; i < around; i++) width += Vector3.Distance(On(skin, partRing, partAt, (float)i / around), On(skin, across, bodyAt, (float)i / around)) / around;
        float length = MathF.Max(partLength, bodyLength);
        int rows = Math.Clamp((int)MathF.Round(width / (length / around)), 1, MostRows);
        var slot = skin.Corners.Find(c => c.Point == across[0]).Slot;

        var even = Enumerable.Range(0, around).Select(i => (float)i / around).ToArray();
        var (last, lastAt) = (partRing, partAt);
        for (int row = 1; row <= rows; row++)
        {
            float t = row / (rows + 1f);
            var ring = new List<int>(around);
            for (int i = 0; i < around; i++) ring.Add(skin.Add(Vector3.Lerp(On(skin, partRing, partAt, even[i]), On(skin, across, bodyAt, even[i]), t), default));
            Zip(last, lastAt, (row - 1) / (rows + 1f), ring, even, t);
            (last, lastAt) = (ring, even);
        }
        Zip(last, lastAt, rows / (rows + 1f), across, bodyAt, 1f);

        void Zip(List<int> from, float[] fromAt, float fromV, List<int> to, float[] toAt, float toV)
        {
            int i = 0, j = 0;
            while (i < from.Count || j < to.Count)
            {
                float nextFrom = i < from.Count ? At(fromAt, i + 1) : float.MaxValue, nextTo = j < to.Count ? At(toAt, j + 1) : float.MaxValue;
                if (nextFrom <= nextTo)
                {
                    skin.Add(Corner(from, fromAt, i + 1, fromV), Corner(from, fromAt, i, fromV), Corner(to, toAt, j, toV));
                    i++;
                }
                else
                {
                    skin.Add(Corner(to, toAt, j, toV), Corner(to, toAt, j + 1, toV), Corner(from, fromAt, i, fromV));
                    j++;
                }
            }
        }

        PartCorner Corner(List<int> ring, float[] at, int i, float v)
        {
            var uv = new Vector2(At(at, i) * length, v * width);
            return new PartCorner(ring[i % ring.Count], default, uv, slot, uv, area);
        }
    }

    private static float At(float[] at, int i) => i >= at.Length ? 1f : at[i];

    /// <summary>How far around (0..1) each point of a ring is, and the length of it.</summary>
    private static (float[] At, float Length) Along(PartSkin skin, List<int> ring)
    {
        var at = new float[ring.Count];
        float length = 0f;
        for (int i = 0; i < ring.Count; i++)
        {
            at[i] = length;
            length += Vector3.Distance(skin.Points[ring[i]], skin.Points[ring[(i + 1) % ring.Count]]);
        }
        for (int i = 0; i < at.Length; i++) at[i] /= length;
        return (at, length);
    }

    private static Vector3 On(PartSkin skin, List<int> ring, float[] at, float t)
    {
        int i = Array.BinarySearch(at, t);
        if (i < 0) i = ~i - 1;
        float from = at[i], to = At(at, i + 1);
        return Vector3.Lerp(skin.Points[ring[i]], skin.Points[ring[(i + 1) % ring.Count]], to > from ? (t - from) / (to - from) : 0f);
    }

    /// <summary>The ring from the point on that makes it run beside the other one best.</summary>
    private static List<int> Turned(PartSkin skin, List<int> beside, List<int> ring)
    {
        const int samples = 24;
        var (besideAt, _) = Along(skin, beside);
        var targets = Enumerable.Range(0, samples).Select(i => On(skin, beside, besideAt, (float)i / samples)).ToArray();
        (float best, var found) = (float.MaxValue, ring);
        for (int start = 0; start < ring.Count; start++)
        {
            var turned = ring.Skip(start).Concat(ring.Take(start)).ToList();
            var (at, _) = Along(skin, turned);
            float off = 0f;
            for (int i = 0; i < samples && off < best; i++) off += Vector3.DistanceSquared(targets[i], On(skin, turned, at, (float)i / samples));
            if (off < best) (best, found) = (off, turned);
        }
        return found;
    }

    // ------------------------------------------------------------------ blend

    private void Blend(PartSkin skin, int firstNew, List<int> partRing, List<int> bodyRing)
    {
        int count = skin.Points.Count;
        var near = new bool[count];
        for (int i = 0; i < count; i++)
        {
            float a = _bodyShape.Distance(skin.Points[i]).Distance, b = _partShape.Distance(skin.Points[i]).Distance;
            near[i] = i >= firstNew || Near(a, b, _blend) > 0f;
        }
        // The cuts always move, also where the blend is too narrow to reach them.
        foreach (int p in partRing.Concat(bodyRing)) near[p] = true;

        var beside = new HashSet<int>[count];
        for (int i = 0; i < skin.Corners.Count; i += 3)
            for (int k = 0; k < 3; k++)
            {
                int p = skin.Corners[i + k].Point;
                if (!near[p]) continue;
                beside[p] ??= new HashSet<int>();
                beside[p].Add(skin.Corners[i + (k + 1) % 3].Point);
                beside[p].Add(skin.Corners[i + (k + 2) % 3].Point);
            }

        // The band, the cuts and two rows around them get even. What is farther only goes onto the smooth shape.
        var loose = new HashSet<int>(partRing.Concat(bodyRing).Concat(Enumerable.Range(firstNew, count - firstNew)));
        for (int row = 0; row < 2; row++)
            foreach (int p in loose.ToList())
                if (beside[p] != null) loose.UnionWith(beside[p].Where(n => near[n]));
        var order = loose.Order().ToArray();
        var even = new Vector3[order.Length];
        for (int round = 0; round < Rounds; round++)
        {
            for (int i = 0; i < order.Length; i++)
            {
                var middle = Vector3.Zero;
                foreach (int n in beside[order[i]]) middle += skin.Points[n] / beside[order[i]].Count;
                even[i] = Vector3.Lerp(skin.Points[order[i]], middle, 0.5f);
            }
            for (int i = 0; i < order.Length; i++) skin.Points[order[i]] = OnSmooth(even[i], 1);
        }

        var normals = new Dictionary<int, (Vector3 Out, float Share)>();
        for (int i = 0; i < count; i++)
        {
            if (!near[i]) continue;
            var p = skin.Points[i] = OnSmooth(skin.Points[i], Settling);
            var (a, awayFromBody) = _bodyShape.Distance(p);
            var (b, awayFromPart) = _partShape.Distance(p);
            float ofPart = Math.Clamp(0.5f + 0.5f * (a - b) / _blend, 0f, 1f);
            var facing = awayFromBody * (1f - ofPart) + awayFromPart * ofPart;
            float share = i >= firstNew ? 1f : Near(a, b, _blend);
            if (facing.LengthSquared() > 1e-8f) normals[i] = (Vector3.Normalize(facing), share * share * (3f - 2f * share));
            skin.Bones[i] = BoneShares.Mix([.. Shares(_bodyShape, _bodyCorner, _bodyBones, p, 1f - ofPart), .. Shares(_partShape, _partCorner, _partBones, p, ofPart)]);
        }
        for (int i = 0; i < skin.Corners.Count; i++)
        {
            var corner = skin.Corners[i];
            if (!normals.TryGetValue(corner.Point, out var normal)) continue;
            // A new corner has no normal of its own.
            var mixed = corner.Normal == Vector3.Zero ? normal.Out : Vector3.Lerp(corner.Normal, normal.Out, normal.Share);
            skin.Corners[i] = corner with { Normal = mixed.LengthSquared() > 1e-8f ? Vector3.Normalize(mixed) : normal.Out };
        }
    }

    private static (BoneShares, float)[] Shares(PartSurface shape, Func<int, (int A, int B, int C)> corner, List<BoneShares> bones, Vector3 p, float share)
    {
        if (share <= 0f) return [];
        var (_, triangle, of) = shape.Nearest(p);
        var (a, b, c) = corner(triangle);
        return [(bones[a], of.X * share), (bones[b], of.Y * share), (bones[c], of.Z * share)];
    }

    /// <summary>Moves a point onto the smooth shape, the shortest way.</summary>
    private Vector3 OnSmooth(Vector3 p, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            var (a, awayFromBody) = _bodyShape.Distance(p);
            var (b, awayFromPart) = _partShape.Distance(p);
            float ofPart = Math.Clamp(0.5f + 0.5f * (a - b) / _blend, 0f, 1f);
            var steep = awayFromBody * (1f - ofPart) + awayFromPart * ofPart;
            // In a sharp crease the ways out of the parts are against each other. A step is never longer than the blend.
            float slope = MathF.Max(steep.LengthSquared(), 0.1f);
            var step = steep * (Smooth(a, b, _blend) / slope);
            if (step.Length() > _blend) step *= _blend / step.Length();
            p -= step;
        }
        return p;
    }
}

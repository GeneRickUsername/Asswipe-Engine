using System.Numerics;

namespace Asswipe.Shared.Craft;

/// <summary>Triangles, boxes, climbable edges and lids for the parts of a <see cref="HullShell"/> that stamps cut or made.</summary>
internal static class HullShellMesh
{
    /// <summary>Boxes are split until they fill this share of what they stand for and leave every doorway free.</summary>
    private const float FullEnough = 0.7f, SmallBox = 0.2f;
    private const int MostSplits = 7;

    public static void Emit(HullShell shell, CraftMeshData data, int slots)
    {
        foreach (var panel in shell.Panels)
        {
            if (panel.Whole >= 0) continue;
            if (!panel.IsPlating)
            {
                Hole(shell, panel, data);
                continue;
            }
            Plate(panel, data, slots);
            Boxes(shell, panel, data);
        }
        foreach (var trim in shell.Trims)
        {
            var normal = Vector3.Cross(trim.B - trim.A, trim.C - trim.A) + Vector3.Cross(trim.C - trim.A, trim.D - trim.A);
            if (normal.LengthSquared() > 1e-14f) Quad(data, trim.A, trim.B, trim.C, trim.D, Vector3.Normalize(normal), Vector4.One, Uv1(trim.Paint, slots), trim.Tile);
        }
        data.Colliders.AddRange(shell.TrimBoxes);
        foreach (var placed in shell.Placed)
        {
            if (placed.Loose || placed.Stamp.IsHouse && placed.Stamp.Roof) continue;
            if (placed.Stamp.Fill is HullStampFill.Hole && placed.IntoHull) data.OpenHoles++;
            if (placed.Stamp.Fill == HullStampFill.Lid) data.Lids.Add(LidOf(placed));
        }
    }

    private static CraftLid LidOf(PlacedStamp placed)
    {
        var stamp = placed.Stamp;
        bool door = placed.IsDoor;
        // The lid is on the far side of its hinge, which is across it: at the side of a door, at the top of anything else.
        return new CraftLid(placed.Key, placed.Center - placed.Out * (stamp.ThicknessMm * 0.0005f), placed.Out, door ? placed.Up : -placed.Right,
            (door ? stamp.Height : stamp.Width) - 0.01f, (door ? stamp.Width : stamp.Height) - 0.01f, stamp.ThicknessMm, door, placed.IntoHull, stamp);
    }

    internal static Vector2 Uv1(int paint, int slots) => new((Math.Clamp(paint, 0, slots - 1) + 0.5f) / slots, 0f);

    private static void Plate(HullPanel panel, CraftMeshData data, int slots)
    {
        bool glass = panel.Sector == HullSectorKind.Glass;
        var verts = glass ? data.GlassVertices : data.SolidVertices;
        var indices = glass ? data.GlassIndices : data.SolidIndices;
        var corners = panel.Corners;
        var uv1 = Uv1(panel.Paint, slots);
        // Cut pieces of one face share the direction of the pattern, so it goes on across the cuts.
        var along = HullShell.UpOn(panel.Normal);
        for (int side = 0; side < 2; side++)
        {
            bool inner = side == 1;
            uint start = (uint)verts.Count;
            foreach (var c in corners)
            {
                var at = inner ? c.Inner : c.Outer;
                var normal = panel.Smooth && c.Normal.LengthSquared() > 1e-8f ? Vector3.Normalize(c.Normal) : panel.Normal;
                var uv2 = HullCageMesher.ComputeMetricUV2(at, panel.Normal, along, panel.Tile);
                verts.Add(new CraftMeshVertex { Position = at, Normal = inner ? -normal : normal, UV0 = uv2, Color = c.Color, UV1 = uv1, UV2 = uv2 });
            }
            for (int i = 1; i < corners.Count - 1; i++)
            {
                indices.Add(start);
                indices.Add(start + (uint)(inner ? i + 1 : i));
                indices.Add(start + (uint)(inner ? i : i + 1));
            }
        }
        for (int i = 0; i < corners.Count; i++)
        {
            var (a, b) = (corners[i], corners[(i + 1) % corners.Count]);
            if (a.Edge != HullEdgeKind.Bare) continue;
            var normal = Vector3.Cross(b.Outer - a.Outer, panel.Normal);
            if (normal.LengthSquared() > 1e-12f) Quad(data, a.Outer, a.Inner, b.Inner, b.Outer, Vector3.Normalize(normal), a.Color, uv1, panel.Tile);
        }
    }

    internal static void Quad(CraftMeshData data, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Vector4 color, Vector2 uv1, float tile)
    {
        uint start = (uint)data.SolidVertices.Count;
        foreach (var at in (ReadOnlySpan<Vector3>)[a, b, c, d])
        {
            var uv = HullCageMesher.ComputeMetricUV2(at, normal, d - a, tile);
            data.SolidVertices.Add(new CraftMeshVertex { Position = at, Normal = normal, UV0 = uv, Color = color, UV1 = uv1, UV2 = uv });
        }
        foreach (uint i in (ReadOnlySpan<uint>)[0, 1, 2, 0, 2, 3]) data.SolidIndices.Add(start + i);
    }

    /// <summary>The edge of a hole can be climbed like that of any other opening. Bars close it for the body.</summary>
    private static void Hole(HullShell shell, HullPanel hole, CraftMeshData data)
    {
        if (shell.Find(hole.Owner) is not { } placed) return;
        for (int i = 0; i < hole.Corners.Count; i++)
            if (hole.Corners[i].Edge == HullEdgeKind.Cut)
                data.RimEdges.Add(new CraftRimEdge(hole.Corners[i].Outer, hole.Corners[(i + 1) % hole.Corners.Count].Outer, hole.Normal, hole.Face, hole.Sector));
        if (placed.Stamp.Fill == HullStampFill.Bars) Boxes(shell, hole, data);
    }

    // -----------------------------------------------------------------------------------------------------
    // Boxes
    // -----------------------------------------------------------------------------------------------------

    private static void Boxes(HullShell shell, HullPanel panel, CraftMeshData data)
    {
        var free = shell.Placed.Where(p => !p.Loose && p.LetsThrough && p.HostKey == panel.Owner && p.Key != panel.Owner && Vector3.Dot(p.Out, panel.Normal) > 0.15f).ToList();
        Split([.. panel.Corners.Select(c => c.Outer)], 0);

        void Split(List<Vector3> shape, int splits)
        {
            if (shape.Count < 3) return;
            var (box, full, along, across, low, high) = Around(shape, panel);
            bool wide = high.X - low.X >= high.Y - low.Y;
            float longest = wide ? high.X - low.X : high.Y - low.Y;
            if (longest < 0.01f || full <= 0f) return;
            if (splits < MostSplits && longest > SmallBox && (full < FullEnough || free.Any(hole => Covers(box, along, across, hole))))
            {
                var way = wide ? along : across;
                float at = wide ? (low.X + high.X) * 0.5f : (low.Y + high.Y) * 0.5f;
                Split(Half(shape, way, at, 1f), splits + 1);
                Split(Half(shape, way, at, -1f), splits + 1);
                return;
            }
            data.Colliders.Add(box);
        }
    }

    /// <summary>The box around a flat shape that it fills best, and how much of it that is.</summary>
    private static (CraftColliderSlab Box, float Full, Vector3 Along, Vector3 Across, Vector2 Low, Vector2 High) Around(List<Vector3> shape, HullPanel panel)
    {
        var sum = Vector3.Zero;
        for (int i = 1; i < shape.Count - 1; i++) sum += Vector3.Cross(shape[i] - shape[0], shape[i + 1] - shape[0]);
        float area = sum.Length() * 0.5f, thick = MathF.Max(0.02f, panel.ThicknessMm * 0.001f);
        (CraftColliderSlab, float, Vector3, Vector3, Vector2, Vector2) best = default;
        float least = float.MaxValue;
        for (int i = -1; i < shape.Count; i++)
        {
            var along = i < 0 ? panel.Along : shape[(i + 1) % shape.Count] - shape[i];
            along -= panel.Normal * Vector3.Dot(along, panel.Normal);
            if (along.LengthSquared() < 1e-8f) continue;
            along = Vector3.Normalize(along);
            var across = Vector3.Cross(panel.Normal, along);
            Vector2 low = new(float.MaxValue), high = new(float.MinValue);
            foreach (var p in shape)
            {
                var flat = new Vector2(Vector3.Dot(p, along), Vector3.Dot(p, across));
                (low, high) = (Vector2.Min(low, flat), Vector2.Max(high, flat));
            }
            var size = high - low;
            // The first one, along the cut, unless another is clearly better.
            if (size.X * size.Y > least * 0.98f) continue;
            least = size.X * size.Y;
            var mid = (low + high) * 0.5f;
            var center = along * mid.X + across * mid.Y + panel.Normal * (Vector3.Dot(shape[0], panel.Normal) - thick * 0.5f);
            var slab = new CraftColliderSlab(center, HullShell.Turned(along, across, panel.Normal), new Vector3(MathF.Max(0.02f, size.X), MathF.Max(0.02f, size.Y), thick), panel.Face, panel.Sector);
            best = (slab, least > 1e-8f ? area / least : 0f, along, across, low, high);
        }
        return best;
    }

    private static List<Vector3> Half(List<Vector3> shape, Vector3 way, float at, float sign)
    {
        var kept = new List<Vector3>();
        for (int i = 0; i < shape.Count; i++)
        {
            var (a, b) = (shape[i], shape[(i + 1) % shape.Count]);
            float here = (Vector3.Dot(a, way) - at) * sign, there = (Vector3.Dot(b, way) - at) * sign;
            if (here >= 0f) kept.Add(a);
            if (here * there < 0f) kept.Add(Vector3.Lerp(a, b, here / (here - there)));
        }
        return kept;
    }

    /// <summary>Whether a box is in a hole that people go through, by more than they would notice.</summary>
    private static bool Covers(in CraftColliderSlab box, Vector3 along, Vector3 across, PlacedStamp hole)
    {
        const float Slack = 0.02f;
        if (MathF.Abs(hole.High(box.Center)) > 0.6f) return false;
        Vector3 x = along * (box.Size.X * 0.5f), y = across * (box.Size.Y * 0.5f);
        List<Vector2> corners = [hole.Flat(box.Center - x - y), hole.Flat(box.Center + x - y), hole.Flat(box.Center + x + y), hole.Flat(box.Center - x + y)];
        return !Apart(corners, hole.Outline, Slack) && !Apart(hole.Outline, corners, Slack);
    }

    private static bool Apart(List<Vector2> a, List<Vector2> b, float slack)
    {
        for (int i = 0; i < a.Count; i++)
        {
            Vector2 from = a[i], d = a[(i + 1) % a.Count] - from;
            if (d.LengthSquared() < 1e-10f) continue;
            var outward = Vector2.Normalize(new Vector2(d.Y, -d.X));
            float nearest = float.MaxValue;
            foreach (var p in b) nearest = MathF.Min(nearest, Vector2.Dot(p - from, outward));
            if (nearest > -slack) return true;
        }
        return false;
    }
}

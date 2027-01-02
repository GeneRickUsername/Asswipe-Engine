using System.Numerics;

namespace Asswipe.Shared.Craft;

/// <summary>
/// The plating of a <see cref="HullCage"/> with its <see cref="HullStamp"/>s cut into it. The plating is a list of flat pieces with an
/// outside and an inside. A stamp cuts its outline out of the pieces under it and leaves what belongs there: nothing, glass, a lid,
/// bars or a house. The walls of a house are pieces as well, so that windows and doors are cut into them the same way.
/// </summary>
public sealed partial class HullShell
{
    /// <summary>A surface that is turned away further than this (cosine) is not what a stamp is on.</summary>
    private const float Facing = 0.15f;
    /// <summary>How far (m) the plating may be from where a stamp was put, after the hull was reshaped.</summary>
    private const float Search = 1.5f;
    private const float Tiny = 1e-5f, LeastArea = 1e-6f, Sunk = 0.02f;
    private const int MostDeep = 4, IdBits = 20;

    public List<HullPanel> Panels { get; } = [];
    public List<HullTrim> Trims { get; } = [];
    public List<PlacedStamp> Placed { get; } = [];
    /// <summary>Boxes of frames.</summary>
    internal List<CraftColliderSlab> TrimBoxes { get; } = [];
    private readonly Dictionary<int, PlacedStamp> _byKey = [];
    private IReadOnlyList<HullStamp> _stamps = [];

    public static int IdOf(int key) => key & ((1 << IdBits) - 1);
    public PlacedStamp? Find(int key) => _byKey.GetValueOrDefault(key);

    internal void Apply(IReadOnlyList<HullStamp> stamps)
    {
        _stamps = stamps;
        foreach (var stamp in stamps)
            if (stamp.Parent == 0) PutBoth(stamp, null, 0);
    }

    private void PutBoth(HullStamp stamp, PlacedStamp? host, int deep)
    {
        if (deep >= MostDeep) return;
        bool flipped = host?.Flipped ?? false;
        Put(stamp, host, flipped, 0, deep);
        // In the middle the other one would be in the same place.
        if (stamp.Mirror && (MathF.Abs(stamp.Position.X) > 0.02f || MathF.Abs(stamp.Out.X) > 0.02f)) Put(stamp, host, !flipped, 1 << (IdBits + deep), deep);
    }

    private void Put(HullStamp stamp, PlacedStamp? host, bool flipped, int bit, int deep)
    {
        var placed = new PlacedStamp { Stamp = stamp, Host = host, Flipped = flipped, Key = stamp.Id | (host?.Key ?? 0) & ~((1 << IdBits) - 1) | bit };
        placed.IntoHull = host == null || host.IntoHull && host.LetsThrough;
        placed.Outline = stamp.Outline();
        Placed.Add(placed);
        _byKey[placed.Key] = placed;
        if (!Land(placed)) { placed.Loose = true; return; }
        if (stamp.IsHouse) Raise(placed);
        else Open(placed);
        foreach (var child in _stamps)
            if (child.Parent == stamp.Id) PutBoth(child, placed, deep + 1);
    }

    // -----------------------------------------------------------------------------------------------------
    // Finding the plating
    // -----------------------------------------------------------------------------------------------------

    /// <summary>Slides a stamp onto the plating and works out how it is turned.</summary>
    private bool Land(PlacedStamp placed)
    {
        var (stamp, host) = (placed.Stamp, placed.Host);
        var flip = new Vector3(placed.Flipped ? -1f : 1f, 1f, 1f);
        Vector3 at = stamp.Position * flip, way = stamp.Out * flip;
        if (host != null) (at, way) = (host.FromLocal(at), host.TurnFromLocal(way));
        if (!(way.LengthSquared() > 1e-8f)) return false;
        way = Vector3.Normalize(way);
        float turn = placed.Flipped ? -stamp.Turn : stamp.Turn;
        Frame(placed, at, way, turn);
        // What is on a house is looked for through all of it, so that it stays on its wall when the house gets another size.
        float reach = host == null ? Search : Search + MathF.Max(host.Stamp.Rise + host.Stamp.RoofPeak, MathF.Max(host.Stamp.Width, host.Stamp.Height));
        if (Under(placed.HostKey, at, way, reach) is not { } first) return false;
        at += way * first.Along;
        Frame(placed, at, way, turn);
        if (stamp.Upright) return true;
        // On something round it lies on what is under all of it.
        var normals = first.Panel.Normal;
        var half = new Vector2(stamp.Width, stamp.Height) * 0.45f;
        foreach (var side in (ReadOnlySpan<Vector2>)[new(half.X, 0f), new(-half.X, 0f), new(0f, half.Y), new(0f, -half.Y)])
            if (Under(placed.HostKey, placed.At(side), way, MathF.Max(0.1f, side.Length())) is { } found && Vector3.Dot(found.Panel.Normal, first.Panel.Normal) > 0.5f) normals += found.Panel.Normal;
        Frame(placed, at, Vector3.Normalize(normals), turn);
        return true;
    }

    private static void Frame(PlacedStamp placed, Vector3 at, Vector3 way, float turn)
    {
        var up = UpOn(way);
        var right = Vector3.Cross(up, way);
        var (sin, cos) = MathF.SinCos(turn * MathF.PI / 180f);
        (placed.Center, placed.Out, placed.Right, placed.Up) = (at, way, right * cos + up * sin, up * cos - right * sin);
    }

    /// <summary>Which way is up for someone who looks at a surface: up, or forward on a deck.</summary>
    public static Vector3 UpOn(Vector3 normal)
    {
        var up = MathF.Abs(normal.Y) > 0.9f ? Vector3.UnitZ : Vector3.UnitY;
        return Vector3.Normalize(up - normal * Vector3.Dot(up, normal));
    }

    /// <summary>The surface of a host nearest to a point, along a line through it.</summary>
    private (HullPanel Panel, float Along)? Under(int on, Vector3 at, Vector3 way, float reach)
    {
        (HullPanel, float)? best = null;
        float nearest = reach;
        foreach (var panel in Panels)
        {
            if (panel.On != on || Vector3.Dot(panel.Normal, way) < Facing || !Hits(panel, at, way, out float t) || MathF.Abs(t) > nearest) continue;
            (nearest, best) = (MathF.Abs(t), (panel, t));
        }
        return best;
    }

    private static bool Hits(HullPanel panel, Vector3 from, Vector3 way, out float t)
    {
        t = 0f;
        var c = panel.Corners;
        for (int i = 1; i < c.Count - 1; i++)
        {
            Vector3 a = c[0].Outer, e1 = c[i].Outer - a, e2 = c[i + 1].Outer - a, h = Vector3.Cross(way, e2);
            float det = Vector3.Dot(e1, h);
            if (MathF.Abs(det) < 1e-9f) continue;
            var s = from - a;
            float u = Vector3.Dot(s, h) / det;
            if (u < -1e-4f || u > 1.0001f) continue;
            var q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(way, q) / det;
            if (v < -1e-4f || u + v > 1.0001f) continue;
            t = Vector3.Dot(e2, q) / det;
            return true;
        }
        return false;
    }

    /// <summary>What a line from outside meets first. Holes and lids count, so that they can be picked.</summary>
    public HullPick? Pick(Vector3 from, Vector3 way)
    {
        HullPick? best = null;
        float nearest = float.MaxValue;
        foreach (var panel in Panels)
        {
            if (Vector3.Dot(panel.Normal, way) >= 0f || !Hits(panel, from, way, out float t) || t < 0f || t >= nearest) continue;
            (nearest, best) = (t, new HullPick(t, from + way * t, panel.Normal, panel.Owner, panel.Face, panel.Sector));
        }
        var side = new HullPanel();
        foreach (var trim in Trims)
        {
            if (!_byKey.ContainsKey(trim.Owner)) continue;
            side.Corners = [new() { Outer = trim.A }, new() { Outer = trim.B }, new() { Outer = trim.C }, new() { Outer = trim.D }];
            var normal = Vector3.Cross(trim.B - trim.A, trim.C - trim.A);
            if (normal.LengthSquared() < 1e-12f || Vector3.Dot(normal, way) >= 0f || !Hits(side, from, way, out float t) || t < 0f || t >= nearest) continue;
            (nearest, best) = (t, new HullPick(t, from + way * t, Vector3.Normalize(normal), trim.Owner, -1, HullSectorKind.Solid));
        }
        return best;
    }

    // -----------------------------------------------------------------------------------------------------
    // Cutting
    // -----------------------------------------------------------------------------------------------------

    /// <summary>A hatch, a window or a plain hole, with the frame around it.</summary>
    private void Open(PlacedStamp placed)
    {
        var stamp = placed.Stamp;
        // Everything that lies on the plating is measured before there is a hole in it.
        if (stamp.RimWidth > 0.001f) Rim(placed);
        if (stamp.Fill == HullStampFill.Bars) Bars(placed);
        if (stamp.Fill != HullStampFill.Closed) Cut(placed, placed.Outline, stamp.Fill);
    }

    private void Cut(PlacedStamp placed, List<Vector2> outline, HullStampFill fill)
    {
        Vector2 low = outline[0], high = outline[0];
        foreach (var p in outline) (low, high) = (Vector2.Min(low, p), Vector2.Max(high, p));
        float reach = Math.Clamp((high - low).Length() * 0.5f, 0.3f, 1.2f);
        // The box around it first: that leaves four large pieces and a few small ones instead of a fan of splinters.
        var lines = new List<(Vector2 A, Vector2 B)> { (low, new(high.X, low.Y)), (new(high.X, low.Y), high), (high, new(low.X, high.Y)), (new(low.X, high.Y), low) };
        if (outline.Count != 4)
            for (int i = 0; i < outline.Count; i++) lines.Add((outline[i], outline[(i + 1) % outline.Count]));

        var holes = new List<HullPanel>();
        for (int at = Panels.Count - 1; at >= 0; at--)
        {
            var panel = Panels[at];
            if (panel.On != placed.HostKey || panel.Owner != placed.HostKey || !panel.IsPlating || Vector3.Dot(panel.Normal, placed.Out) < Facing) continue;
            var left = new List<HullPanel>();
            bool cut = false;
            foreach (var flat in Flattened(panel))
            {
                var inside = flat.Corners;
                for (int i = 0; i < inside.Count; i++)
                {
                    var corner = inside[i];
                    corner.Flat = placed.Flat(corner.Outer);
                    inside[i] = corner;
                }
                var pieces = new List<HullPanel>();
                foreach (var (a, b) in lines)
                {
                    Split(inside, a, b, out var outside, out inside);
                    if (FlatArea(outside) > LeastArea)
                    {
                        var piece = flat.With(outside);
                        piece.Along = placed.Right * (b - a).X + placed.Up * (b - a).Y;
                        pieces.Add(piece);
                    }
                    if (FlatArea(inside) <= LeastArea) break;
                }
                var hole = FlatArea(inside) > LeastArea ? flat.With(inside) : null;
                if (hole == null || MathF.Abs(placed.High(hole.Middle)) > reach) { left.Add(flat); continue; }
                cut = true;
                left.AddRange(pieces);
                hole.Owner = placed.Key;
                holes.Add(hole);
            }
            if (!cut) continue;
            Panels.RemoveAt(at);
            Panels.AddRange(left);
        }
        Edges(placed, holes);
        foreach (var hole in holes) Fill(placed, hole, fill);
    }

    /// <summary>The plating shows its thickness around a hole.</summary>
    private void Edges(PlacedStamp placed, List<HullPanel> holes)
    {
        const float Beside = 0.001f;
        foreach (var hole in holes)
            for (int i = 0; i < hole.Corners.Count; i++)
            {
                var (a, b) = (hole.Corners[i], hole.Corners[(i + 1) % hole.Corners.Count]);
                if (a.Edge == HullEdgeKind.Bare) continue;
                if (a.Edge == HullEdgeKind.Joined)
                {
                    // Where the hole goes on in the next piece there is no side. At the end of what is cut there is.
                    Vector2 p = placed.Flat(a.Outer), q = placed.Flat(b.Outer), d = q - p;
                    if (d.LengthSquared() < 1e-10f) continue;
                    d = Vector2.Normalize(d);
                    var past = (p + q) * 0.5f + new Vector2(d.Y, -d.X) * Beside;
                    if (holes.Any(other => other != hole && Within(past, other.Corners.ConvertAll(c => placed.Flat(c.Outer))))) continue;
                }
                Trims.Add(new HullTrim(b.Outer, b.Inner, a.Inner, a.Outer, hole.On, hole.Paint, hole.Tile));
            }
    }

    /// <summary>Whether a point is inside a convex outline that goes counter-clockwise.</summary>
    internal static bool Within(Vector2 point, List<Vector2> outline)
    {
        for (int i = 0; i < outline.Count; i++)
        {
            Vector2 a = outline[i], d = outline[(i + 1) % outline.Count] - a, p = point - a;
            if (d.X * p.Y - d.Y * p.X < 0f) return false;
        }
        return outline.Count > 2;
    }

    private void Fill(PlacedStamp placed, HullPanel hole, HullStampFill fill)
    {
        hole.Sector = fill switch { HullStampFill.Glass => HullSectorKind.Glass, HullStampFill.Lid => HullSectorKind.Hatch, _ => HullSectorKind.Open };
        if (fill == HullStampFill.Glass)
        {
            (hole.Material, hole.ThicknessMm) = (HullMaterialKind.ArmoredGlass, placed.Stamp.ThicknessMm);
            for (int i = 0; i < hole.Corners.Count; i++)
            {
                var c = hole.Corners[i];
                var (outer, inner) = (c.Outer, c.Inner);
                float deep = (inner - outer).Length(), half = deep > Tiny ? MathF.Min(0.4f, hole.ThicknessMm * 0.0005f / deep) : 0f;
                (c.Outer, c.Inner, c.Edge, c.Normal) = (Vector3.Lerp(outer, inner, 0.5f - half), Vector3.Lerp(outer, inner, 0.5f + half), HullEdgeKind.Joined, hole.Normal);
                hole.Corners[i] = c;
            }
            hole.Along = placed.Right;
        }
        Panels.Add(hole);
    }

    /// <summary>A piece whose corners are not in one plane as triangles.</summary>
    private static IEnumerable<HullPanel> Flattened(HullPanel panel)
    {
        bool even = true;
        foreach (var c in panel.Corners) even &= MathF.Abs(Vector3.Dot(c.Outer - panel.Corners[0].Outer, panel.Normal)) < 0.001f;
        if (even) { yield return panel.With([.. panel.Corners]); yield break; }
        for (int i = 1; i < panel.Corners.Count - 1; i++)
        {
            var (a, b, c) = (panel.Corners[0], panel.Corners[i], panel.Corners[i + 1]);
            if (i > 1) a.Edge = HullEdgeKind.Joined;
            if (i < panel.Corners.Count - 2) c.Edge = HullEdgeKind.Joined;
            var normal = Vector3.Cross(b.Outer - a.Outer, c.Outer - a.Outer);
            if (normal.LengthSquared() < 1e-12f) continue;
            var piece = panel.With([a, b, c]);
            piece.Normal = Vector3.Normalize(normal);
            yield return piece;
        }
    }

    /// <summary>Cuts a convex piece along a line. Inside is to the left of it.</summary>
    private static void Split(List<HullCorner> from, Vector2 a, Vector2 b, out List<HullCorner> outside, out List<HullCorner> inside)
    {
        (outside, inside) = (new(from.Count + 1), new(from.Count + 1));
        var along = Vector2.Normalize(b - a);
        float Side(in HullCorner c)
        {
            var d = c.Flat - a;
            float side = along.X * d.Y - along.Y * d.X;
            return MathF.Abs(side) < Tiny ? 0f : side;
        }
        for (int i = 0; i < from.Count; i++)
        {
            var (c, next) = (from[i], from[(i + 1) % from.Count]);
            float here = Side(c), there = Side(next);
            if (here >= 0f) inside.Add(c with { Edge = here == 0f && there <= 0f ? HullEdgeKind.Cut : c.Edge });
            if (here <= 0f) outside.Add(c with { Edge = here == 0f && there > 0f ? HullEdgeKind.Joined : c.Edge });
            if (here * there >= 0f) continue;
            var between = HullCorner.Between(c, next, here / (here - there));
            inside.Add(between with { Edge = here > 0f ? HullEdgeKind.Cut : c.Edge });
            outside.Add(between with { Edge = here > 0f ? c.Edge : HullEdgeKind.Joined });
        }
        // Only the pieces that stay are told apart from the hole by their edges.
        for (int i = 0; i < outside.Count; i++)
            if (outside[i].Edge == HullEdgeKind.Cut) outside[i] = outside[i] with { Edge = HullEdgeKind.Joined };
    }

    private static float FlatArea(List<HullCorner> corners)
    {
        float sum = 0f;
        for (int i = 0; i < corners.Count; i++)
        {
            var (p, q) = (corners[i].Flat, corners[(i + 1) % corners.Count].Flat);
            sum += p.X * q.Y - p.Y * q.X;
        }
        return corners.Count < 3 ? 0f : sum * 0.5f;
    }
}

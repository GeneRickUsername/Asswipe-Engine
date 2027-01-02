using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>Makes a belt: a band that is pulled tight round the body, so it goes straight across every hollow.</summary>
public static class ClothBelt
{
    private const int Steps = 56;

    public static MeshData Build(ClothBody body, SoftPart part, int layer, ClothSurface? under = null)
    {
        var write = new ClothWriter(body, part);
        float middle = body.Waist + part.Height, half = part.Width * 0.5f;
        var skin = Slice(body, middle);
        if (skin.Count < 3) return write.Done();

        // The widest of what is under it, so that it clears the body at both edges.
        var over = under == null ? [] : new[] { middle, middle + half * 0.4f, middle - half * 0.4f }.SelectMany(under.Slice).ToList();
        var hull = Hull((over.Count > 0 ? skin.Concat(over) : skin.Concat(Slice(body, middle + half)).Concat(Slice(body, middle - half))).Select(p => new Vector2(p.At.X, p.At.Z)).ToList());
        if (hull.Count < 3) return write.Done();
        float round = 0f;
        for (int i = 0; i < hull.Count; i++) round += Vector2.Distance(hull[i], hull[(i + 1) % hull.Count]);
        if (round < 1e-4f) return write.Done();

        float off = (over.Count > 0 ? 0f : body.Fit.SkinGap + MathF.Max(0, layer) * body.Fit.LayerGap) + part.Loose;
        var ring = new (Vector3 At, Vector3 Out, SkinPoint Skin)[Steps];
        int side = 0;
        float passed = 0f;
        for (int s = 0; s < Steps; s++)
        {
            float want = round * s / Steps;
            while (passed + Vector2.Distance(hull[side], hull[(side + 1) % hull.Count]) < want && side + 1 < hull.Count)
                passed += Vector2.Distance(hull[side], hull[++side % hull.Count]);
            var (a, b) = (hull[side], hull[(side + 1) % hull.Count]);
            float length = Vector2.Distance(a, b);
            var at = Vector2.Lerp(a, b, length > 1e-6f ? Math.Clamp((want - passed) / length, 0f, 1f) : 0f);
            var near = skin.MinBy(p => Vector2.DistanceSquared(new Vector2(p.At.X, p.At.Z), at));
            float droop = part.Droop * Math.Clamp((at.Y - body.Middle.Z) / 0.15f, -1f, 1f) * 0.5f;
            ring[s] = (new Vector3(at.X, middle - droop, at.Y), default, near with { At = new Vector3(at.X, middle - droop, at.Y) });
        }
        for (int s = 0; s < Steps; s++)
        {
            var along = ring[(s + 1) % Steps].At - ring[(s + Steps - 1) % Steps].At;
            var away = new Vector3(-along.Z, 0f, along.X);
            away = away.LengthSquared() > 1e-12f ? Vector3.Normalize(away) : Vector3.UnitZ;
            if (Vector3.Dot(away, ring[s].At - body.Axis(Limb.Torso, middle)) < 0f) away = -away;
            ring[s] = (ring[s].At + away * off, away, ring[s].Skin with { Out = away });
        }

        bool around = Vector3.Dot(Vector3.Cross(ring[1].At - ring[0].At, Vector3.UnitY), ring[0].Out) > 0f;
        var up = Vector3.UnitY * half;
        for (int s = 0; s < Steps; s++)
        {
            var (p, q) = around ? (ring[s], ring[(s + 1) % Steps]) : (ring[(s + 1) % Steps], ring[s]);
            var (thickP, thickQ) = (p.Out * part.Thickness, q.Out * part.Thickness);
            Quad(p.At + thickP - up, q.At + thickQ - up, q.At + thickQ + up, p.At + thickP + up, p.Out, q.Out);
            Quad(q.At - up, p.At - up, p.At + up, q.At + up, -q.Out, -p.Out, swap: true);
            Quad(p.At + thickP + up, q.At + thickQ + up, q.At + up, p.At + up, Vector3.UnitY, Vector3.UnitY);
            Quad(p.At - up, q.At - up, q.At + thickQ - up, p.At + thickP - up, -Vector3.UnitY, -Vector3.UnitY);

            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 first, Vector3 second, bool swap = false)
            {
                var (from, to) = swap ? (q.Skin, p.Skin) : (p.Skin, q.Skin);
                write.Triangle(new(a, first, from), new(b, second, to), new(c, second, to));
                write.Triangle(new(a, first, from), new(c, second, to), new(d, first, from));
            }
        }
        return write.Done();
    }

    /// <summary>Where the skin of the body, without the arms, crosses a height.</summary>
    internal static List<SkinPoint> Slice(ClothBody body, float height)
    {
        var points = new List<SkinPoint>();
        foreach (var (a, b, c) in body.Triangles)
            foreach (var (i, j) in new[] { (a, b), (b, c), (c, a) })
            {
                var (p, q) = (body.Points[i], body.Points[j]);
                if (i > j || p.At.Y > height == q.At.Y > height || p.Arm > 0.3f || q.Arm > 0.3f) continue;
                points.Add(SkinPoint.Between(p, q, (height - p.At.Y) / (q.At.Y - p.At.Y)));
            }
        return points;
    }

    internal static List<Vector2> Hull(List<Vector2> points)
    {
        points.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        var hull = new List<Vector2>();
        for (int pass = 0; pass < 2; pass++)
        {
            int start = hull.Count;
            foreach (var p in points)
            {
                while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], p) <= 0f) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
            points.Reverse();
        }
        return hull;

        static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
    }
}

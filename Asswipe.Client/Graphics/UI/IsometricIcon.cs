using System.Numerics;

namespace Asswipe.Client.Graphics.UI;

/// <summary>A flat-coloured triangle of an icon's model (linear RGB).</summary>
public readonly record struct IconTriangle(Vector3 A, Vector3 B, Vector3 C, Vector3 Color);

/// <summary>
/// Draws a small model into an RGBA8 image with a fixed isometric camera (front, right and above: models face +Z), fitted
/// to the picture. A plain CPU rasterizer: icons are tiny and drawn once, so it needs no GPU pass.
/// </summary>
public static class IsometricIcon
{
    private const int Supersample = 2;
    private static readonly Vector3 Toward = Vector3.Normalize(Vector3.One);
    private static readonly Vector3 Right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, Toward));
    private static readonly Vector3 Up = Vector3.Cross(Toward, Right);
    private static readonly Vector3 Light = Vector3.Normalize(new Vector3(0.3f, 1f, 0.6f));

    /// <summary>Straight-alpha RGBA8 of <paramref name="size"/> pixels square; empty pixels have alpha 0.</summary>
    public static byte[] Render(IReadOnlyList<IconTriangle> triangles, int size, bool encodeSrgb = false)
    {
        var rgba = new byte[size * size * 4];
        static Vector3 Project(Vector3 p) => new(Vector3.Dot(p, Right), Vector3.Dot(p, Up), Vector3.Dot(p, Toward));

        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var t in triangles)
            foreach (var p in new[] { Project(t.A), Project(t.B), Project(t.C) })
            {
                min = Vector2.Min(min, new Vector2(p.X, p.Y));
                max = Vector2.Max(max, new Vector2(p.X, p.Y));
            }
        float extent = MathF.Max(max.X - min.X, max.Y - min.Y);
        if (!(extent > 1e-6f) || !float.IsFinite(extent)) return rgba;

        int wide = size * Supersample;
        float scale = wide * 0.9f / extent;
        Vector2 middle = (min + max) * 0.5f;
        var depth = new float[wide * wide];
        var colour = new Vector3[wide * wide];
        Array.Fill(depth, float.MinValue);

        Vector3 Screen(Vector3 world)
        {
            var p = Project(world);
            return new Vector3((p.X - middle.X) * scale + wide * 0.5f, wide * 0.5f - (p.Y - middle.Y) * scale, p.Z);
        }

        foreach (var t in triangles)
        {
            Vector3 a = Screen(t.A), b = Screen(t.B), c = Screen(t.C);
            float area = Edge(a, b, c.X, c.Y);
            if (MathF.Abs(area) < 1e-6f) continue;

            var normal = Vector3.Cross(t.B - t.A, t.C - t.A);
            normal = normal.LengthSquared() > 1e-20f ? Vector3.Normalize(normal) : Toward;
            if (Vector3.Dot(normal, Toward) < 0f) normal = -normal; // two-sided
            var shaded = t.Color * (0.45f + 0.75f * MathF.Max(0f, Vector3.Dot(normal, Light)));

            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))));
            int x1 = Math.Min(wide - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))));
            int y1 = Math.Min(wide - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                float wa = Edge(b, c, px, py) / area, wb = Edge(c, a, px, py) / area, wc = 1f - wa - wb;
                if (wa < 0f || wb < 0f || wc < 0f) continue;
                float z = wa * a.Z + wb * b.Z + wc * c.Z;
                int i = y * wide + x;
                if (z <= depth[i]) continue;
                depth[i] = z;
                colour[i] = shaded;
            }
        }

        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            Vector3 sum = default;
            int covered = 0;
            for (int sy = 0; sy < Supersample; sy++)
            for (int sx = 0; sx < Supersample; sx++)
            {
                int i = (y * Supersample + sy) * wide + x * Supersample + sx;
                if (depth[i] == float.MinValue) continue;
                sum += colour[i];
                covered++;
            }
            if (covered == 0) continue;
            var mean = Vector3.Clamp(sum / covered, Vector3.Zero, Vector3.One);
            int at = (y * size + x) * 4;
            rgba[at] = Byte(mean.X, encodeSrgb);
            rgba[at + 1] = Byte(mean.Y, encodeSrgb);
            rgba[at + 2] = Byte(mean.Z, encodeSrgb);
            rgba[at + 3] = (byte)(255 * covered / (Supersample * Supersample));
        }
        return rgba;
    }

    private static float Edge(Vector3 a, Vector3 b, float x, float y) => (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X);

    private static byte Byte(float linear, bool encodeSrgb)
    {
        float v = !encodeSrgb ? linear : linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
        return (byte)(v * 255f + 0.5f);
    }
}

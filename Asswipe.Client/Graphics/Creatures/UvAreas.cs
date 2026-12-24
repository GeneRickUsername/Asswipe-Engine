using System.Numerics;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>
/// Gives each piece of a creature an area of its own in one UV map, as big as its skin is, so a wound is as sharp
/// everywhere and damage on one part never shows on another.
/// </summary>
public static class UvAreas
{
    /// <param name="gap">Share of the map that stays free around each area.</param>
    public static void Pack(PartSkin skin, int areas, float gap)
    {
        var (low, high) = (new Vector2[areas], new Vector2[areas]);
        Array.Fill(low, new Vector2(float.MaxValue));
        Array.Fill(high, new Vector2(float.MinValue));
        var (metres, onMap) = (new float[areas], new float[areas]);
        for (int i = 0; i < skin.Corners.Count; i += 3)
        {
            var (a, b, c) = (skin.Corners[i], skin.Corners[i + 1], skin.Corners[i + 2]);
            foreach (var uv in new[] { a.Uv, b.Uv, c.Uv }) (low[a.Area], high[a.Area]) = (Vector2.Min(low[a.Area], uv), Vector2.Max(high[a.Area], uv));
            var pa = skin.Points[a.Point];
            metres[a.Area] += Vector3.Cross(skin.Points[b.Point] - pa, skin.Points[c.Point] - pa).Length();
            Vector2 ab = b.Uv - a.Uv, ac = c.Uv - a.Uv;
            onMap[a.Area] += MathF.Abs(ab.X * ac.Y - ab.Y * ac.X);
        }

        // Every area in metres, tall ones first.
        var size = new Vector2[areas];
        for (int i = 0; i < areas; i++)
            if (low[i].X <= high[i].X) size[i] = Vector2.Max(high[i] - low[i], new Vector2(1e-4f)) * (onMap[i] > 1e-12f ? MathF.Sqrt(metres[i] / onMap[i]) : 1f);
        var order = Enumerable.Range(0, areas).Where(i => size[i] != Vector2.Zero).OrderByDescending(i => size[i].Y).ThenBy(i => i).ToArray();

        var at = new Vector2[areas];
        float small = 0f, big = 1e-3f;
        while (!Fits(big)) big *= 2f;
        for (int i = 0; i < 24; i++)
        {
            float side = (small + big) * 0.5f;
            if (Fits(side)) big = side; else small = side;
        }
        Fits(big);

        for (int i = 0; i < skin.Corners.Count; i++)
        {
            var c = skin.Corners[i];
            var within = (c.Uv - low[c.Area]) / Vector2.Max(high[c.Area] - low[c.Area], new Vector2(1e-9f));
            skin.Corners[i] = c with { Uv = (at[c.Area] + within * size[c.Area]) / big };
        }

        // Puts them in rows on a square map this wide (m).
        bool Fits(float side)
        {
            float free = side * gap, x = free, y = free, row = 0f;
            foreach (int i in order)
            {
                if (x + size[i].X + free > side) (x, y, row) = (free, y + row + free, 0f);
                if (x + size[i].X + free > side || y + size[i].Y + free > side) return false;
                at[i] = new Vector2(x, y);
                x += size[i].X + free;
                row = MathF.Max(row, size[i].Y);
            }
            return true;
        }
    }
}

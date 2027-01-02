using System.Numerics;

namespace Asswipe.Shared.Craft;

/// <summary>What a stamp puts on the plating: frames, bars and houses.</summary>
public sealed partial class HullShell
{
    /// <summary>The longest side (m) of a wall that follows a round deck.</summary>
    private const float LongestStep = 0.5f;
    private const float BarEvery = 0.12f, BarThick = 0.022f, LeastSolidRim = 0.04f;

    /// <summary>How high the plating is above the middle of a stamp.</summary>
    private float? Ground(PlacedStamp placed, Vector2 flat) => Under(placed.HostKey, placed.At(flat), placed.Out, Search)?.Along;

    /// <summary>An outline with more corners where the plating under it isn't straight.</summary>
    private List<Vector2> Following(PlacedStamp placed, List<Vector2> outline)
    {
        var all = new List<Vector2>();
        for (int i = 0; i < outline.Count; i++)
        {
            Vector2 a = outline[i], b = outline[(i + 1) % outline.Count];
            all.Add(a);
            // An even number, so that the ridge of a deck gets a corner.
            int steps = Math.Max(2, 2 * (int)MathF.Ceiling(Vector2.Distance(a, b) / (2f * LongestStep)));
            var heights = new float[steps + 1];
            for (int k = 0; k <= steps; k++) heights[k] = Ground(placed, Vector2.Lerp(a, b, (float)k / steps)) ?? 0f;
            bool straight = true;
            for (int k = 1; k < steps; k++) straight &= MathF.Abs(heights[k] - float.Lerp(heights[0], heights[steps], (float)k / steps)) < 0.01f;
            if (straight) continue;
            for (int k = 1; k < steps; k++) all.Add(Vector2.Lerp(a, b, (float)k / steps));
        }
        return all;
    }

    /// <summary>An outline made larger on every side, or smaller.</summary>
    internal static List<Vector2> Grown(List<Vector2> outline, float by)
    {
        static Vector2 Away(Vector2 a, Vector2 b) { var d = Vector2.Normalize(b - a); return new Vector2(d.Y, -d.X); }
        int n = outline.Count;
        var made = new List<Vector2>(n);
        for (int i = 0; i < n; i++)
        {
            Vector2 before = Away(outline[(i + n - 1) % n], outline[i]), after = Away(outline[i], outline[(i + 1) % n]);
            made.Add(outline[i] + (before + after) * (by / MathF.Max(0.2f, 1f + Vector2.Dot(before, after))));
        }
        return made;
    }

    private void Rim(PlacedStamp placed)
    {
        var stamp = placed.Stamp;
        var inner = Following(placed, placed.Outline);
        var outer = Grown(inner, stamp.RimWidth);
        int n = inner.Count;
        float[] Heights(List<Vector2> points) => [.. points.Select(p => Ground(placed, p) ?? 0f)];
        var (low, edge) = (Heights(inner), Heights(outer));
        float tile = HullMaterials.SpecOf(stamp.Material).DetailTileMetres;
        void Side(Vector3 a, Vector3 b, Vector3 c, Vector3 d) => Trims.Add(new HullTrim(a, b, c, d, placed.Key, stamp.Paint, tile));
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            Vector3 Top(List<Vector2> ring, float[] heights, int k) => placed.At(ring[k], heights[k] + stamp.RimHeight);
            Vector3 Foot(List<Vector2> ring, float[] heights, int k) => placed.At(ring[k], heights[k] - 0.005f);
            Side(Top(inner, low, i), Top(outer, edge, i), Top(outer, edge, j), Top(inner, low, j));
            Side(Foot(outer, edge, i), Foot(outer, edge, j), Top(outer, edge, j), Top(outer, edge, i));
            Side(Foot(inner, low, j), Foot(inner, low, i), Top(inner, low, i), Top(inner, low, j));
            if (stamp.RimHeight < LeastSolidRim) continue;
            Vector3 from = (Top(inner, low, i) + Top(outer, edge, i)) * 0.5f, to = (Top(inner, low, j) + Top(outer, edge, j)) * 0.5f, along = to - from;
            float length = along.Length();
            if (length < 0.02f) continue;
            along /= length;
            var up = Vector3.Normalize(placed.Out - along * Vector3.Dot(placed.Out, along));
            TrimBoxes.Add(new CraftColliderSlab((from + to) * 0.5f - up * (stamp.RimHeight * 0.5f), Turned(along, Vector3.Cross(up, along), up), new Vector3(length, stamp.RimWidth, stamp.RimHeight), -1, HullSectorKind.Solid));
        }
    }

    private void Bars(PlacedStamp placed)
    {
        var stamp = placed.Stamp;
        int count = Math.Max(1, (int)MathF.Round(stamp.Width / BarEvery) - 1);
        float deep = (Under(placed.HostKey, placed.Center, placed.Out, Search)?.Panel.ThicknessMm ?? 0f) * 0.0005f;
        for (int i = 1; i <= count; i++)
        {
            float x = stamp.Width * ((float)i / (count + 1) - 0.5f), low = float.MaxValue, high = float.MinValue;
            for (int k = 0; k < placed.Outline.Count; k++)
            {
                Vector2 a = placed.Outline[k], b = placed.Outline[(k + 1) % placed.Outline.Count];
                if ((a.X - x) * (b.X - x) > 0f || MathF.Abs(a.X - b.X) < Tiny) continue;
                float y = float.Lerp(a.Y, b.Y, (x - a.X) / (b.X - a.X));
                (low, high) = (MathF.Min(low, y), MathF.Max(high, y));
            }
            if (high <= low) continue;
            Vector3 foot = placed.At(new(x, low), (Ground(placed, new(x, low)) ?? 0f) - deep), head = placed.At(new(x, high), (Ground(placed, new(x, high)) ?? 0f) - deep);
            Vector3 r = placed.Right * (BarThick * 0.5f), o = placed.Out * (BarThick * 0.5f);
            Vector3[] around = [-r - o, r - o, r + o, o - r];
            for (int k = 0; k < 4; k++)
                // Right, up and out are right-handed, so this way round shows the outside of the bar.
                Trims.Add(new HullTrim(head + around[k], head + around[(k + 1) % 4], foot + around[(k + 1) % 4], foot + around[k], placed.Key, stamp.Paint, 1f));
        }
    }

    // -----------------------------------------------------------------------------------------------------
    // Houses
    // -----------------------------------------------------------------------------------------------------

    private void Raise(PlacedStamp placed)
    {
        var stamp = placed.Stamp;
        float thick = Math.Clamp(stamp.ThicknessMm * 0.001f, 0.004f, MathF.Min(stamp.Width, stamp.Height) * 0.3f);
        var foot = Following(placed, placed.Outline);
        var head = foot.ConvertAll(p => p * (1f - Math.Clamp(stamp.Taper, 0f, 0.9f)));
        List<Vector2> footIn = Grown(foot, -thick), headIn = Grown(head, -thick);
        // Where there is no deck it goes down as far as elsewhere.
        var under = Under(placed.HostKey, placed.Center, placed.Out, Search);
        float sunk = MathF.Min(Sunk, (under?.Panel.ThicknessMm ?? 20f) * 0.0006f);
        float?[] found = [.. foot.Select(p => Ground(placed, p))];
        float lowest = found.Min() ?? 0f;
        bool bareDeck = under?.Panel.IsPlating != true;
        float Bottom(Vector2 p) => bareDeck ? lowest - thick : (Ground(placed, p) ?? lowest) - sunk;
        int n = foot.Count;
        float inside = stamp.Roof ? stamp.Rise - thick : stamp.Rise;

        HullPanel Piece(params (Vector3 Outer, Vector3 Inner)[] corners)
        {
            var panel = new HullPanel
            {
                Owner = placed.Key, On = placed.Key, Sector = HullSectorKind.Solid, Material = stamp.Material, Paint = stamp.Paint,
                ThicknessMm = stamp.ThicknessMm, Tile = HullMaterials.SpecOf(stamp.Material).DetailTileMetres,
                Corners = [.. corners.Select(c => new HullCorner { Outer = c.Outer, Inner = c.Inner, Color = Vector4.One })]
            };
            var normal = Vector3.Zero;
            for (int i = 1; i < corners.Length - 1; i++) normal += Vector3.Cross(corners[i].Outer - corners[0].Outer, corners[i + 1].Outer - corners[0].Outer);
            panel.Normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : placed.Out;
            if (panel.Area > LeastArea) Panels.Add(panel);
            return panel;
        }

        // Over an open deck it needs a floor of its own.
        if (stamp.Fill == HullStampFill.Closed && bareDeck)
            Piece([.. placed.Outline.Select(p => (placed.At(p, lowest), placed.At(p, lowest - thick)))]);
        var walls = new (Vector3 Outer, Vector3 Inner)[n];
        for (int i = 0; i < n; i++) walls[i] = (placed.At(foot[i], Bottom(foot[i])), placed.At(footIn[i], Bottom(footIn[i])));
        // The walls stand on the edge of what is cut out of the deck.
        if (stamp.Fill != HullStampFill.Closed) Cut(placed, Grown(placed.Outline, -thick * 0.5f), stamp.Fill);

        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            var wall = Piece(walls[i], walls[j], (placed.At(head[j], stamp.Rise), placed.At(headIn[j], inside)), (placed.At(head[i], stamp.Rise), placed.At(headIn[i], inside)));
            if (!stamp.Roof && wall.Corners.Count > 2) wall.Corners[2] = wall.Corners[2] with { Edge = HullEdgeKind.Bare };
        }
        if (stamp.Roof) Cover(placed, head, headIn, inside, Piece);
    }

    private static void Cover(PlacedStamp placed, List<Vector2> head, List<Vector2> headIn, float inside, Func<(Vector3, Vector3)[], HullPanel> piece)
    {
        var stamp = placed.Stamp;
        (Vector3, Vector3) Eave(int i) => (placed.At(head[i], stamp.Rise), placed.At(headIn[i], inside));
        if (stamp.RoofPeak < 0.01f) { piece([.. Enumerable.Range(0, head.Count).Select(Eave)]); return; }
        float peak = stamp.Rise + stamp.RoofPeak, under = inside + stamp.RoofPeak;
        (Vector3, Vector3) Ridge(Vector2 at, Vector2 atIn) => (placed.At(at, peak), placed.At(atIn, under));
        if (stamp.Shape != HullStampShape.Square || stamp.Corner >= 0.005f)
        {
            // A cone or a cap.
            for (int i = 0; i < head.Count; i++) piece([Eave(i), Eave((i + 1) % head.Count), Ridge(Vector2.Zero, Vector2.Zero)]);
            return;
        }
        // Two slopes, with the ridge along the longer side.
        float share = 1f - Math.Clamp(stamp.Taper, 0f, 0.9f), thick = stamp.ThicknessMm * 0.001f;
        bool forward = stamp.Height >= stamp.Width;
        float end = (forward ? stamp.Height : stamp.Width) * 0.5f * share;
        Vector2 way = forward ? Vector2.UnitY : Vector2.UnitX;
        var (near, far) = (Ridge(-way * end, -way * (end - thick)), Ridge(way * end, way * (end - thick)));
        for (int i = 0; i < head.Count; i++)
        {
            int j = (i + 1) % head.Count;
            var d = head[j] - head[i];
            float turned = Vector2.Dot(d, way);
            if (MathF.Abs(turned) < d.Length() * 0.5f) piece([Eave(i), Eave(j), Vector2.Dot(head[i], way) > 0f ? far : near]);
            else if (head[i].Length() > 0f)
            {
                // A long side that was split up gets its share of the ridge.
                (Vector3, Vector3) Over(int k)
                {
                    float t = (Vector2.Dot(head[k], way) + end) / (2f * end);
                    return (Vector3.Lerp(near.Item1, far.Item1, t), Vector3.Lerp(near.Item2, far.Item2, t));
                }
                piece([Eave(i), Eave(j), Over(j), Over(i)]);
            }
        }
    }

    internal static Quaternion Turned(Vector3 x, Vector3 y, Vector3 z) => Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, 0f, 0f, 0f, 1f)));
}

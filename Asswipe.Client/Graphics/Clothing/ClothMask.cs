using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>
/// Makes what goes round the face: a mask with holes for the eyes, a scarf over the nose and mouth, or, when it is narrow, the strap of an eye patch. It
/// lies on the face, and from the nose and the chin it can hang down instead of going in under them.
/// </summary>
public static class ClothMask
{
    private const float Degrees = 4f, RowHeight = 0.008f, Far = 0.45f;

    private static (float Top, float Bottom) Ends(ClothBody body, SoftPart part, float turn)
    {
        float round = MathF.Abs(turn) / MathF.PI, t = Math.Clamp((round - 0.12f) / 0.55f, 0f, 1f), brow = body.HeadLow.Y;
        t = t * t * (3f - 2f * t);
        float tilt = part.MaskTilt * MathF.Sin(turn), ahead = MathF.Max(0f, 1f - round / 0.5f);
        float top = brow + float.Lerp(part.MaskTop, part.MaskTopBack, t) + tilt, bottom = brow + float.Lerp(part.MaskBottom, part.MaskBottomBack, t) + tilt - part.MaskPoint * ahead;
        return (top, MathF.Min(bottom, top - 0.003f));
    }

    public static bool Covers(ClothBody body, SoftPart part, in SkinPoint p)
    {
        if (p.Arm > 0.5f) return false;
        float turn = MathF.Atan2(p.At.X - body.HeadMiddle.X, p.At.Z - body.HeadMiddle.Z);
        if (MathF.Abs(turn) > part.MaskWrap * MathF.PI / 180f) return false;
        var (top, bottom) = Ends(body, part, turn);
        return p.At.Y <= top && p.At.Y >= bottom && ClothHelmet.FromHoles(part, body.HeadMiddle, body.HeadLow.Y, p.At) >= 0f;
    }

    public static MeshData Build(ClothBody body, SoftPart part, ClothSurface under)
    {
        bool ring = part.MaskWrap >= 179f;
        float wrap = MathF.Min(part.MaskWrap, 180f) * MathF.PI / 180f;
        int around = Math.Max(4, (int)MathF.Ceiling(wrap * 2f * 180f / MathF.PI / Degrees)), columns = ring ? around : around + 1;
        float Turn(int s) => -wrap + wrap * 2f * s / around;
        float tallest = Enumerable.Range(0, columns).Max(s => Ends(body, part, Turn(s)) is var e ? e.Top - e.Bottom : 0f);
        int rows = Math.Clamp((int)MathF.Ceiling(tallest / RowHeight), 2, 60);
        float off = part.Loose + part.Thickness, straight = Math.Clamp(part.Smooth, 0f, 1f);
        var away = new float[columns, rows + 1];
        var on = new SkinPoint[columns, rows + 1];
        for (int s = 0; s < columns; s++)
        {
            var (top, bottom) = Ends(body, part, Turn(s));
            var way = Way(s);
            for (int r = 0; r <= rows; r++)
            {
                float y = float.Lerp(top, bottom, r / (float)rows), before = r > 0 ? away[s, r - 1] : 0.08f;
                var from = body.HeadMiddle with { Y = y } + way * Far;
                bool hit = under.Cast(from, -way, Far, null, out var found, out _);
                on[s, r] = hit ? found : r > 0 ? on[s, r - 1] : new SkinPoint(from, way, body.Only(body.Fit.Head), 0f, 0f, 0f, 0f, 1f);
                away[s, r] = hit ? Vector3.Dot(found.At - body.HeadMiddle, way) + off : before;
                // Out from the forehead to the nose it follows, and past that it hangs.
                if (r > 0) away[s, r] = MathF.Max(away[s, r], before - (top - bottom) / rows * float.Lerp(4f, 0.25f, Math.Clamp(part.MaskHang, 0f, 1f)));
            }
        }
        // Drawn tight it goes straight from one high place to the next.
        for (int r = 0; r <= rows && straight > 0f; r++)
        {
            var hull = ClothBelt.Hull(Enumerable.Range(0, columns).Select(s => Flat(s) * away[s, r]).ToList());
            if (hull.Count < 3) continue;
            for (int s = 0; s < columns; s++) away[s, r] = float.Lerp(away[s, r], MathF.Max(away[s, r], ClothCollar.Reach(hull, Vector2.Zero, Flat(s))), straight);
        }

        var at = new Vector3[columns, rows + 1];
        var inside = new float[columns, rows + 1];
        for (int s = 0; s < columns; s++)
        {
            var (top, bottom) = Ends(body, part, Turn(s));
            for (int r = 0; r <= rows; r++)
            {
                at[s, r] = body.HeadMiddle with { Y = float.Lerp(top, bottom, r / (float)rows) } + Way(s) * away[s, r];
                inside[s, r] = ClothHelmet.FromHoles(part, body.HeadMiddle, body.HeadLow.Y, at[s, r]);
                if (MathF.Abs(inside[s, r]) < 0.0006f) inside[s, r] = 0f;
            }
        }
        var sheet = new ClothSheet(body, part);
        var head = body.Only(body.Fit.Head);
        var lattice = new ClothLattice(sheet, at, inside, (p, s, r) =>
        {
            // On the head it goes with that alone. What hangs on the chest goes with the chest.
            float t = Math.Clamp((body.NeckBase + 0.05f - p.Y) / 0.08f, 0f, 1f);
            return new SkinPoint(p, Way(s), t > 0f ? Pull.Between(head, on[s, r].Pull, t) : head, 0f, 0f, 0f, 0f, 1f);
        });
        for (int s = 0; s < around; s++)
            for (int r = 0; r < rows; r++) lattice.Quad((s, r + 1), ((s + 1) % columns, r + 1), ((s + 1) % columns, r), (s, r));
        sheet.Close();
        return sheet.Done();

        Vector3 Way(int s) => new(MathF.Sin(Turn(s)), 0f, MathF.Cos(Turn(s)));
        Vector2 Flat(int s) => new(MathF.Sin(Turn(s)), MathF.Cos(Turn(s)));
    }
}

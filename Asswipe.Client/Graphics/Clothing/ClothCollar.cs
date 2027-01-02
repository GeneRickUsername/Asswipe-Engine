using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>Makes a collar: a band that stands round the neck, and folds over and down onto the shoulders if it is asked to.</summary>
public static class ClothCollar
{
    private const int Around = 48, Rise = 4, Falls = 7;

    private static float Front(float turn) { float c = MathF.Max(0f, MathF.Cos(turn)); return c * c; }

    public static bool Covers(ClothBody body, SoftPart part, in SkinPoint p)
    {
        var away = p.At - body.Joints[Limb.Head][0];
        float turn = MathF.Atan2(away.X, away.Z), low = body.NeckBase + part.Base - part.Dip * Front(turn);
        return p.Arm < 0.3f && p.At.Y >= low && p.At.Y <= low + part.Stand && MathF.Abs(turn) * 180f / MathF.PI >= part.Gap;
    }

    public static MeshData Build(ClothBody body, SoftPart part, ClothSurface under)
    {
        var sheet = new ClothSheet(body, part);
        float height = body.NeckBase + part.Base + part.Stand;
        // The neck, and not the shoulders that it stands on.
        var neck = ClothBelt.Slice(body, MathF.Max(height, body.NeckBase + 0.03f));
        var hull = ClothBelt.Hull(neck.Select(p => new Vector2(p.At.X, p.At.Z)).ToList());
        if (hull.Count < 3) return sheet.Done();
        var middle = new Vector2(hull.Average(p => p.X), hull.Average(p => p.Y));
        var pull = body.Only(body.Fit.Neck);
        float gap = Math.Clamp(part.Gap, 0f, 170f) * MathF.PI / 180f, off = body.Fit.SkinGap + part.Loose + part.Thickness;
        bool folds = part.Fall > 0.001f;
        int rows = Rise + (folds ? Falls + 1 : 0);
        var made = new int[Around + 1, rows + 1];
        for (int s = 0; s <= Around; s++)
        {
            float turn = gap + (MathF.Tau - gap * 2f) * s / Around, front = Front(turn);
            var way = new Vector2(MathF.Sin(turn), MathF.Cos(turn));
            float wide = Reach(hull, middle, way) + off, top = height - part.Dip * front;
            // The fold goes down and out, and slides on outward where it comes to the shoulders.
            float length = part.Fall + part.Points * front, step = length / Falls;
            var fall = Vector2.Normalize(new Vector2(part.Spread, -MathF.Max(length, 0.001f)));
            var bend = new Vector2(part.Thickness + 0.004f, 0.002f);
            for (int r = 0; r <= rows; r++)
            {
                float share;
                Vector2 to;
                if (r <= Rise)
                {
                    share = 0.5f * (1f - r / (float)Rise);
                    to = new Vector2(part.Spread * 0.25f * share, -part.Stand * share * 2f);
                }
                else
                {
                    share = 0.5f + 0.5f * (r - Rise - 1) / Falls;
                    if (r > Rise + 1) bend += fall * step;
                    to = bend;
                }
                var at = At(to);
                var skin = new SkinPoint(at, new Vector3(way.X, 0f, way.Y), pull, 0f, 0f, 0f, 0f, 1f);
                if (under.Cast(at with { Y = body.NeckBase + 0.25f }, -Vector3.UnitY, 0.7f, null, out var on, out _, false))
                {
                    float least = on.At.Y + part.Thickness + (r > Rise ? 0.004f : -0.004f);
                    if (at.Y < least)
                    {
                        if (r > Rise + 1)
                        {
                            float rise = MathF.Min(step, MathF.Abs(least - (at.Y - fall.Y * step)));
                            bend.X += MathF.Sqrt(step * step - rise * rise) - fall.X * step;
                            at = At(bend);
                            if (under.Cast(at with { Y = body.NeckBase + 0.25f }, -Vector3.UnitY, 0.7f, null, out on, out _, false)) least = on.At.Y + part.Thickness + 0.004f;
                        }
                        at.Y = MathF.Max(at.Y, least);
                        bend.Y = r > Rise ? at.Y - top : bend.Y;
                    }
                    skin = skin with { Pull = Pull.Between(pull, on.Pull, share) };
                }
                made[s, r] = sheet.Add(at, skin);
            }

            Vector3 At(Vector2 to)
            {
                var flat = middle + way * (wide + to.X);
                return new Vector3(flat.X, top + to.Y, flat.Y);
            }
        }
        for (int s = 0; s < Around; s++)
            for (int r = 0; r < rows; r++)
                // The part that stands is seen from the neck where it is folded over, and from outside where it isn't.
                if (folds) sheet.Quad(made[s, r + 1], made[s + 1, r + 1], made[s + 1, r], made[s, r]);
                else sheet.Quad(made[s, r], made[s + 1, r], made[s + 1, r + 1], made[s, r + 1]);
        sheet.Close();
        return sheet.Done();
    }

    /// <summary>How far it is from the middle to the edge of a shape.</summary>
    internal static float Reach(List<Vector2> hull, Vector2 middle, Vector2 way)
    {
        float far = 0f;
        for (int i = 0; i < hull.Count; i++)
        {
            Vector2 a = hull[i] - middle, side = hull[(i + 1) % hull.Count] - hull[i];
            float det = way.X * side.Y - way.Y * side.X;
            if (MathF.Abs(det) < 1e-9f) continue;
            float t = (a.X * side.Y - a.Y * side.X) / det, u = (a.X * way.Y - a.Y * way.X) / det;
            if (u is >= -1e-4f and <= 1.0001f && t > far) far = t;
        }
        return far;
    }
}

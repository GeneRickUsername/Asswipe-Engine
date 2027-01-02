using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>
/// Makes a helmet: a dome over the skull that goes straight down below its widest place, cut off at a rim that can be at another height in front, at the
/// ears and behind, and cut out round the eyes and the mouth. It moves with the head alone.
/// </summary>
public sealed class ClothHelmet(ClothBody body, SoftPart part, float lift)
{
    private const int Around = 128, Dome = 18, BrimRows = 4;
    private const float RowHeight = 0.009f;

    private readonly float _brow = body.HeadLow.Y;
    private readonly Vector3 _middle = body.HeadMiddle;
    private readonly Vector3 _half = (body.HeadHigh - body.HeadLow) * 0.5f + new Vector3(lift + part.Loose + part.Thickness);

    /// <summary>Above this it is a dome.</summary>
    private float Widest => _brow + 0.02f;
    private float Top => body.HeadHigh.Y + lift + part.Loose + part.Thickness + part.Crown;

    /// <summary>One number in front, one at the ears and one behind, and smoothly from one to the next.</summary>
    private static float Round(float turn, float front, float side, float back, float point = 0f)
    {
        float share = MathF.Abs(MathF.IEEERemainder(turn, MathF.Tau)) / (MathF.PI * 0.5f);
        return share < 1f ? float.Lerp(front, side, float.Lerp(Ease(0.4f, 0.8f, share), MathF.Min(1f, share * 1.15f), point)) : float.Lerp(side, back, Ease(0.3f, 0.75f, share - 1f));
    }

    private static float Ease(float from, float to, float at)
    {
        float t = Math.Clamp((at - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private float Rim(float turn) => _brow + Round(turn, part.RimFront, part.RimSide, part.RimBack, part.RimPoint);

    /// <summary>How far a place is from the edge of the helmet: more than 0 is helmet.</summary>
    public float Inside(Vector3 at) => Inside(at, MathF.Atan2(at.X - _middle.X, at.Z - _middle.Z));

    private float Inside(Vector3 at, float turn) => MathF.Min(at.Y - Rim(turn), FromHoles(at));

    private float FromHoles(Vector3 at)
    {
        if (part.BandTop > 0f) return _brow + part.BandTop - at.Y;
        if (at.Z < _middle.Z || part.EyeWidth <= 0f && part.MouthGap <= 0f) return 1f;
        float x = MathF.Abs(at.X - _middle.X), eyes = _brow - part.EyeDown, y = at.Y - eyes, hole = 1f;
        if (part.EyeWidth > 0f)
        {
            // An almond: two arcs that meet in points.
            float a = part.EyeWidth, b = MathF.Max(0.004f, part.EyeHeight), ex = (x - part.EyeApart) / a;
            hole = MathF.Min(hole, (MathF.Abs(y) / b + ex * ex - 1f) * b * 0.8f);
        }
        if (part.MouthGap > 0f) hole = MathF.Min(hole, MathF.Max(x - part.MouthGap * 0.5f, y));
        if (part.NoseWidth > 0f && part.NoseLength > 0f)
        {
            // Wider toward its end, which is round.
            float half = part.NoseWidth * 0.5f * (1f + 0.6f * Math.Clamp(-y / part.NoseLength, 0f, 1f)), below = MathF.Max(0f, half - part.NoseLength - y);
            hole = MathF.Max(hole, half - MathF.Sqrt(x * x + below * below));
        }
        return hole;
    }

    private Vector3 At(float turn, float y, float wide)
    {
        var way = new Vector3(MathF.Sin(turn), 0f, MathF.Cos(turn));
        float below = Math.Clamp((_brow - y) / 0.18f, 0f, 1f), side = way.X * way.X;
        float out_ = part.Widen * below + part.EarBulge * side * Ease(-0.02f, 0.035f, _brow - y) + part.Step * Ease(-0.012f, 0.004f, y - _brow);
        float ridge = MathF.Exp(-MathF.Pow(way.X * _half.X / 0.014f, 2f)) * part.Keel * (wide < 0.02f ? 0f : 1f);
        return new Vector3(_middle.X + way.X * (_half.X * wide + out_ * wide), y, _middle.Z + way.Z * ((_half.Z + out_ + ridge) * wide));
    }

    /// <summary>Creases the crown along its top, and pinches it in front.</summary>
    private Vector3 Shaped(Vector3 at)
    {
        float high = Ease(0.35f, 1f, (at.Y - Widest) / MathF.Max(0.01f, Top - Widest)), x = at.X - _middle.X, ahead = (at.Z - _middle.Z) / _half.Z;
        if (part.Dent > 0f)
        {
            // A drop: wide behind, and narrow in front.
            float wide = _half.X * (0.42f - 0.18f * ahead);
            at.Y -= part.Dent * high * MathF.Exp(-MathF.Pow(x / wide, 2f)) * (1f - Ease(0.45f, 1f, MathF.Abs(ahead)));
        }
        if (part.Pinch > 0f) at.X -= MathF.Sign(x) * part.Pinch * high * Ease(0.15f, 0.6f, ahead) * Ease(0.1f, 0.5f, MathF.Abs(x) / _half.X);
        return at;
    }

    public MeshData Build()
    {
        var sheet = new ClothSheet(body, part);
        var pull = body.Only(body.Fit.Head);
        float lowest = _brow + MathF.Min(part.RimFront, MathF.Min(part.RimSide, part.RimBack)) ;
        int walls = Math.Max(1, (int)MathF.Ceiling((Widest - lowest) / RowHeight));
        int rows = Dome + walls;
        var at = new Vector3[Around, rows + 1];
        var inside = new float[Around, rows + 1];
        float square = part.Peak >= 0f ? float.Lerp(2.25f, 1.25f, MathF.Min(1f, part.Peak)) : float.Lerp(2.25f, 5f, MathF.Min(1f, -part.Peak));
        for (int s = 0; s < Around; s++)
        {
            float turn = MathF.Tau * s / Around;
            for (int r = 0; r <= rows; r++)
            {
                float y = Widest, wide = 1f;
                if (r < Dome)
                {
                    float round = MathF.PI * 0.5f * r / Dome;
                    wide = MathF.Pow(MathF.Sin(round), 2f / square);
                    float high = MathF.Pow(MathF.Cos(round), 2f / square) * (Top - Widest);
                    y += high;
                }
                else y = float.Lerp(Widest, MathF.Min(Widest - 0.002f, Rim(turn)), (r - Dome) / (float)walls);
                at[s, r] = At(turn, y, wide);
                // The ridge goes over the top too.
                if (r < Dome && part.Keel > 0f) at[s, r].Y += part.Keel * MathF.Exp(-MathF.Pow((at[s, r].X - _middle.X) / 0.014f, 2f)) * (1f - wide);
                if (r < Dome) at[s, r] = Shaped(at[s, r]);
                inside[s, r] = FromHoles(at[s, r]);
                if (MathF.Abs(inside[s, r]) < 0.0006f) inside[s, r] = 0f;
            }
        }

        var kept = new Dictionary<(int, int), int>();
        var crossed = new Dictionary<((int, int), (int, int)), int>();
        var rim = new HashSet<int>();
        for (int s = 0; s < Around; s++)
            for (int r = 0; r < rows; r++)
            {
                var (a, b, c, d) = ((s, r + 1), ((s + 1) % Around, r + 1), ((s + 1) % Around, r), (s, r));
                if (r == 0) Cut(a, b, (0, 0));
                else { Cut(a, b, c); Cut(a, c, d); }
            }
        Brim(sheet, rim, pull);
        sheet.Close();
        return sheet.Done();

        SkinPoint Skin(Vector3 p) => new(p, Vector3.Normalize(new Vector3(p.X - _middle.X, MathF.Max(0f, p.Y - _brow), p.Z - _middle.Z)), pull, 0f, 0f, 0f, 0f, 1f);

        int Keep((int S, int R) p)
        {
            if (kept.TryGetValue(p, out int known)) return known;
            int made = kept[p] = sheet.Add(at[p.S, p.R], Skin(at[p.S, p.R]));
            if (p.R == rows) rim.Add(made);
            return made;
        }

        int Cross((int S, int R) p, (int S, int R) q)
        {
            if (inside[p.S, p.R] < 0f) (p, q) = (q, p);
            if (crossed.TryGetValue((p, q), out int known)) return known;
            float t = inside[p.S, p.R] / (inside[p.S, p.R] - inside[q.S, q.R]);
            var place = Vector3.Lerp(at[p.S, p.R], at[q.S, q.R], t);
            int made = crossed[(p, q)] = sheet.Add(place, Skin(place));
            if (p.R == rows && q.R == rows) rim.Add(made);
            return made;
        }

        void Cut((int S, int R) a, (int S, int R) b, (int S, int R) c)
        {
            var corners = new[] { a, b, c };
            var shape = new List<int>(4);
            for (int k = 0; k < 3; k++)
            {
                var (p, q) = (corners[k], corners[(k + 1) % 3]);
                float ip = inside[p.S, p.R], iq = inside[q.S, q.R];
                if (ip >= 0f) shape.Add(Keep(p));
                if (ip > 0f && iq < 0f || ip < 0f && iq > 0f) shape.Add(Cross(p, q));
            }
            for (int k = 1; k + 1 < shape.Count; k++) sheet.Triangles.Add((shape[0], shape[k], shape[k + 1]));
        }
    }

    /// <summary>Bends the rim out into a brim.</summary>
    private void Brim(ClothSheet sheet, HashSet<int> rim, Pull pull)
    {
        if (MathF.Max(part.BrimFront, MathF.Max(part.BrimSide, part.BrimBack)) <= 0.0005f) return;
        var edges = new HashSet<(int A, int B)>();
        foreach (var (a, b, c) in sheet.Triangles) { edges.Add((a, b)); edges.Add((b, c)); edges.Add((c, a)); }
        var open = edges.Where(e => !edges.Contains((e.B, e.A)) && rim.Contains(e.A) && rim.Contains(e.B)).ToList();
                var above = open.SelectMany(e => new[] { e.A, e.B }).Distinct().ToDictionary(i => i, i => i);
        for (int row = 1; row <= BrimRows; row++)
        {
            var below = new Dictionary<int, int>();
            foreach (int i in above.Keys)
            {
                var p = sheet.At[i];
                float turn = MathF.Atan2(p.X - _middle.X, p.Z - _middle.Z), share = row / (float)BrimRows, wide = MathF.Max(0.0006f, Round(turn, part.BrimFront, part.BrimSide, part.BrimBack));
                float slope = (part.BrimSlope - part.BrimUp * Ease(0.35f, 1f, 0.5f - 0.5f * MathF.Cos(turn))) * MathF.PI / 180f;
                var way = new Vector3(MathF.Sin(turn), 0f, MathF.Cos(turn));
                // It leaves the wall in a bend.
                float down = wide * MathF.Sin(slope) * share + 0.006f * (1f - MathF.Exp(-share * 4f)) * MathF.Min(1f, wide / 0.01f);
                below[i] = sheet.Add(p + way * wide * MathF.Cos(slope) * share - Vector3.UnitY * down, new SkinPoint(p, Vector3.Normalize(way + Vector3.UnitY * 0.5f), pull, 0f, 0f, 0f, 0f, 1f));
            }
            foreach (var (a, b) in open) sheet.Quad(above[b], above[a], below[a], below[b]);
            above = below;
        }
    }
}

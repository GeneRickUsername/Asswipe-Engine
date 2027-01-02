using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>
/// Makes a pair of shoes or boots: round the outline of each foot at every height, without the gaps between the toes, and then up the leg. The top can
/// widen and fold down. It can also be only the sole, or only the heel of it.
/// </summary>
public sealed class ClothShoe
{
    private const int Around = 64;
    /// <summary>Below this an outline holds all of the foot that is above it, so that it only gets smaller upward.</summary>
    private const float Instep = 0.14f;

    private readonly ClothBody _body;
    private readonly SoftPart _part;
    private readonly ClothSurface? _under;
    private readonly List<SkinPoint> _leg;
    private readonly Vector2 _heel, _ahead, _across;
    private readonly float _long, _floor, _off;

    private ClothShoe(ClothBody body, SoftPart part, ClothSurface? under, Limb limb)
    {
        (_body, _part, _under, _off) = (body, part, under, part.Loose + part.Thickness + body.Fit.SkinGap);
        _leg = body.Points.Where(p => (limb == Limb.LeftLeg ? p.LeftLeg : p.RightLeg) > 0.5f).ToList();
        _floor = _leg.Min(p => p.At.Y);
        // Roomier by as much as a sock is thick.
        var sock = under?.Slice(_floor + 0.05f).Select(p => _leg.Min(q => Vector3.Distance(q.At, p.At))).Where(d => d < 0.03f).ToList();
        if (sock is { Count: > 0 }) _off += sock.Average() + 0.002f;
        // The way the foot points: from the middle of its back part to the middle of its front part.
        var foot = _leg.Where(p => p.At.Y < _floor + Instep).Select(p => Flat(p.At)).ToList();
        float back = foot.Min(p => p.Y), front = foot.Max(p => p.Y);
        Vector2 Middle(IEnumerable<Vector2> of) => of.ToList() is var all ? new Vector2((all.Min(p => p.X) + all.Max(p => p.X)) * 0.5f, all.Average(p => p.Y)) : default;
        _heel = Middle(foot.Where(p => p.Y < float.Lerp(back, front, 0.25f)));
        _ahead = Vector2.Normalize(Middle(foot.Where(p => p.Y > float.Lerp(back, front, 0.7f))) - _heel);
        _across = new Vector2(_ahead.Y, -_ahead.X);
        _heel += _ahead * foot.Min(p => Vector2.Dot(p - _heel, _ahead));
        _long = foot.Max(p => Vector2.Dot(p - _heel, _ahead));
    }

    private static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    public static bool Covers(ClothBody body, SoftPart part, in SkinPoint p) => p.LeftLeg + p.RightLeg > 0.5f && p.At.Y <= (part.SoleTop > 0f ? part.SoleTop : part.ShoeTop);

    public static MeshData Build(ClothBody body, SoftPart part, ClothSurface? under)
    {
        var sheet = new ClothSheet(body, part);
        foreach (var limb in new[] { Limb.LeftLeg, Limb.RightLeg }) new ClothShoe(body, part, under, limb).Make(sheet);
        return sheet.Done();
    }

    private void Make(ClothSheet sheet)
    {
        bool sole = _part.SoleTop > 0f;
        float top = MathF.Max(_floor + 0.01f, sole ? _part.SoleTop : _part.ShoeTop), low = MathF.Min(top, _floor + Instep);
        var heights = new List<float>();
        int lows = sole ? 2 : (int)MathF.Ceiling((low - _floor) / 0.009f), highs = (int)MathF.Ceiling((top - low) / 0.03f);
        for (int i = 0; i <= lows; i++) heights.Add(float.Lerp(_floor, low, i / (float)lows));
        for (int i = 1; i <= highs; i++) heights.Add(float.Lerp(low, top, i / (float)highs));

        var rings = heights.Select(y => Ring(sole ? _floor : y, y, top)).ToList();
        if (sole) rings.Add(Inward(rings[^1], 0.94f));
        else if (_part.ShoeFold > 0.003f)
        {
            // Over the edge, and down again outside of itself.
            int folds = Math.Max(3, (int)MathF.Ceiling(_part.ShoeFold / 0.02f));
            var (edge, middle) = (rings[^1], Center(rings[^1]));
            for (int i = 1; i <= folds + 1; i++)
            {
                float down = MathF.Max(0f, i - 1) / folds, out_ = (i == 1 ? 0.6f : 1f) * (_part.Thickness + 0.008f) + _part.ShoeFoldOut * down;
                rings.Add(edge.Select(p => p + Vector3.Normalize((p - middle) with { Y = 0f }) * out_ + Vector3.UnitY * (i == 1 ? 0.005f : -_part.ShoeFold * down)).ToArray());
            }
        }

        var made = rings.Select(ring => ring.Select(Put).ToArray()).ToList();
        for (int r = 0; r + 1 < made.Count; r++)
            for (int s = 0; s < Around; s++) sheet.Quad(made[r][s], made[r][(s + 1) % Around], made[r + 1][(s + 1) % Around], made[r + 1][s]);
        // Seen from below when it kicks.
        int under = Put(Center(rings[0]));
        for (int s = 0; s < Around; s++) sheet.Triangles.Add((under, made[0][(s + 1) % Around], made[0][s]));
        sheet.Close(inside: !sole);

        int Put(Vector3 p)
        {
            var skin = _leg.MinBy(q => Vector3.DistanceSquared(q.At, p));
            return sheet.Add(p, skin);
        }
    }

    private static Vector3 Center(Vector3[] ring) => ring.Aggregate(Vector3.Zero, (sum, p) => sum + p / ring.Length);

    private static Vector3[] Inward(Vector3[] ring, float share) => Center(ring) is var middle ? ring.Select(p => Vector3.Lerp(middle, p, share)).ToArray() : ring;

    private Vector3[] Ring(float of, float y, float top)
    {
        float from = of - _off - 0.004f;
        bool foot = of < _floor + Instep;
        var points = _leg.Where(p => p.At.Y >= from - (foot ? 0f : 0.015f) && p.At.Y <= (foot ? MathF.Max(_floor + Instep, from + 0.02f) : of + 0.015f)).Select(p => Flat(p.At)).ToList();
        if (foot && _part.SoleTop > 0f && _part.HeelOnly > 0f)
        {
            points = points.Where(p => Vector2.Dot(p - _heel, _ahead) < _long * _part.HeelOnly).ToList();
        }
        var hull = ClothBelt.Hull(points);
        var middle = hull.Aggregate(Vector2.Zero, (sum, p) => sum + p / hull.Count);
        float up = Math.Clamp((y - _floor - Instep) / MathF.Max(0.02f, top - _floor - Instep), 0f, 1f), wider = _part.ShoeFlare * up * up;
        var ring = new Vector3[Around];
        for (int s = 0; s < Around; s++)
        {
            float turn = MathF.Tau * s / Around;
            // Closer together at the toes and the heel, where the outline bends most.
            turn -= 0.35f * MathF.Sin(2f * turn);
            var way = _ahead * MathF.Cos(turn) + _across * MathF.Sin(turn);
            float far = ClothCollar.Reach(hull, middle, way) + _off;
            if (!foot && _under != null)
            {
                const float reach = 0.16f;
                var out_ = new Vector3(way.X, 0f, way.Y);
                var axis = new Vector3(middle.X, y, middle.Y);
                // Over what is tucked into it, and the sock.
                if (_under.Cast(axis + out_ * reach, -out_, reach, null, out var on, out _) && !_under.Bare) far = MathF.Max(far, Vector3.Dot(on.At - axis, out_) + _part.Thickness + 0.003f);
            }
            var at = middle + way * (far + wider);
            if (foot) at = Toe(at, y);
            ring[s] = new Vector3(at.X, y, at.Y);
        }
        return ring;
    }

    /// <summary>Draws the front of the foot out into a toe cap.</summary>
    private Vector2 Toe(Vector2 at, float y)
    {
        var from = at - _heel;
        float along = Vector2.Dot(from, _ahead), side = Vector2.Dot(from, _across), t = Math.Clamp((along / _long - 0.55f) / 0.45f, 0f, 1.2f);
        if (t <= 0f || _part.HeelOnly > 0f) return at;
        float low = Math.Clamp(1f - (y - _floor - 0.02f) / 0.06f, 0f, 1f);
        return _heel + _ahead * (along + _part.ToeLong * t * t * low) + _across * (side * (1f - Math.Clamp(_part.ToePoint, 0f, 1f) * 0.5f * t * t));
    }
}

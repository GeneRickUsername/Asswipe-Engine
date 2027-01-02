using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>
/// Lays flat pieces on what is under them: each is held in front of the body and pressed on. It takes the bones of what it lies on, so it bends with
/// that. In rows and columns they are buttons, rivets or pouches.
/// </summary>
public static class ClothPanel
{
    private const float Far = 0.8f, Small = 0.03f;

    /// <summary>How far in a piece is pressed: to the middle of the body, or through it below the crotch, because the shins are behind the middle.</summary>
    private static float Reach(ClothBody body, Vector3 at) => at.Y < body.Crotch ? Far + 0.25f : Far;

    /// <summary>One of the copies: its middle, the way out, and its own right and up.</summary>
    private readonly record struct Place(Vector3 Middle, Vector3 Out, Vector3 Right, Vector3 Up, float Side);

    private static IEnumerable<Place> Places(ClothBody body, SoftPart part)
    {
        int columns = Math.Max(1, (int)MathF.Round(part.Columns)), rows = Math.Max(1, (int)MathF.Round(part.Rows));
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                float off = column - (columns - 1) * 0.5f, side = columns > 1 && off < 0f ? -1f : 1f;
                float around = (part.Around + off * part.ColumnStep) * MathF.PI / 180f, pitch = part.Pitch * MathF.PI / 180f, turn = part.Turn * side * MathF.PI / 180f;
                float y = body.Waist + part.Above - row * part.RowGap;
                var flat = new Vector3(MathF.Sin(around), 0f, MathF.Cos(around));
                var right = Vector3.Cross(Vector3.UnitY, flat);
                var away = flat * MathF.Cos(pitch) + Vector3.UnitY * MathF.Sin(pitch);
                var up = Vector3.Cross(away, right);
                var axis = y > body.NeckBase ? body.HeadMiddle with { Y = y } : body.Middle with { Y = y };
                var middle = axis + right * (part.Aside * side + off * part.ColumnGap);
                var (r, u) = (right * MathF.Cos(turn) + up * MathF.Sin(turn), up * MathF.Cos(turn) - right * MathF.Sin(turn));
                yield return new Place(middle, away, r, u, side);
            }
    }

    /// <summary>Half the width at a share of the way down.</summary>
    private static float Half(SoftPart part, float down)
    {
        float half = part.Wide * 0.5f * float.Lerp(1f, part.Narrow, down), at = down * part.Long, left = part.Long - at;
        float round = Math.Clamp(part.Round, 0f, 1f) * MathF.Min(part.Long, part.Wide * MathF.Max(1f, part.Narrow)) * 0.5f, edge = part.Point > 0f ? at : MathF.Min(at, left);
        if (edge < round) half = MathF.Max(0f, half - (round - MathF.Sqrt(MathF.Max(0f, round * round - (round - edge) * (round - edge)))));
        if (part.Point > 0f && left < part.Point) half *= left / part.Point;
        return half;
    }

    public static bool Covers(ClothBody body, SoftPart part, in SkinPoint p)
    {
        if (p.Arm > 0.5f) return false;
        foreach (var place in Places(body, part))
        {
            if (Vector3.Dot(p.Out, place.Out) < 0.2f) continue;
            var to = p.At - place.Middle;
            float down = 0.5f - Vector3.Dot(to, place.Up) / part.Long;
            if (down is >= 0f and <= 1f && MathF.Abs(Vector3.Dot(to, place.Right) - part.Slant * (down - 0.5f) * place.Side) <= Half(part, down)) return true;
        }
        return false;
    }

    public static MeshData Build(ClothBody body, SoftPart part, ClothSurface under)
    {
        var sheet = new ClothSheet(body, part);
        foreach (var place in Places(body, part))
            if (MathF.Max(part.Wide, part.Long) <= Small) Stud(body, part, place, under, sheet);
            else Lay(body, part, place, under, sheet);
        return sheet.Done();
    }

    /// <summary>Something as small as a button doesn't bend. It sits on the one place that it is at.</summary>
    private static void Stud(ClothBody body, SoftPart part, in Place place, ClothSurface under, ClothSheet sheet)
    {
        if (!under.Cast(place.Middle + place.Out * Far, -place.Out, Reach(body, place.Middle), null, out var on, out float free, place.Middle.Y > body.NeckBase) || under.Bare) return;
        var right = place.Right - on.Out * Vector3.Dot(place.Right, on.Out);
        if (right.LengthSquared() < 1e-4f) return;
        right = Vector3.Normalize(right);
        var up = Vector3.Cross(on.Out, right);
        bool round = part.Round > 0.5f;
        int sides = round ? part.Wide > 0.015f ? 12 : 8 : 4;
        float high = part.Loose + part.Thickness;
        var corner = new Vector3[sides];
        for (int i = 0; i < sides; i++)
        {
            float turn = MathF.Tau * (i + (round ? 0f : 0.5f)) / sides, wide = round ? 0.5f : 0.7071f;
            corner[i] = right * MathF.Cos(turn) * part.Wide * wide + up * MathF.Sin(turn) * part.Long * wide;
        }
        int Ring(float share, float lift, int i) => sheet.Add(on.At + corner[i] * share + on.Out * lift, on, free);
        var (rim, inner) = (new int[sides], new int[sides]);
        for (int i = 0; i < sides; i++) (rim[i], inner[i]) = (Ring(1f, high, i), Ring(0.6f, high + part.Bulge * 0.75f, i));
        int top = sheet.Add(on.At + on.Out * (high + part.Bulge), on, free);
        for (int i = 0; i < sides; i++)
        {
            int next = (i + 1) % sides;
            sheet.Quad(rim[i], rim[next], inner[next], inner[i]);
            sheet.Triangles.Add((inner[i], inner[next], top));
        }
        sheet.Close(inside: false, _ => high + 0.001f, -on.Out);
    }

    private static void Lay(ClothBody body, SoftPart part, in Place place, ClothSurface under, ClothSheet sheet)
    {
        bool puffed = part.Bulge > 0.003f;
        float widest = part.Wide * MathF.Max(1f, part.Narrow);
        int across = Math.Clamp((int)MathF.Ceiling(widest / 0.018f), puffed ? 8 : 3, 24), downs = Math.Clamp((int)MathF.Ceiling(part.Long / 0.02f), puffed || part.Round > 0f ? 10 : 3, 60);
        // Finer toward the edges, where it is rounded and puffed.
        float Even(int i, int count) => puffed || part.Round > 0f ? 0.5f - 0.5f * MathF.Cos(MathF.PI * i / count) : i / (float)count;
        var flat = new Vector3[across + 1, downs + 1];
        var on = new SkinPoint[across + 1, downs + 1];
        var free = new float[across + 1, downs + 1];
        var deep = new float[across + 1, downs + 1];
        bool any = false;
        for (int j = 0; j <= downs; j++)
            for (int i = 0; i <= across; i++)
            {
                float down = Even(j, downs), side = Even(i, across) * 2f - 1f;
                flat[i, j] = place.Middle + place.Right * (side * Half(part, down) + part.Slant * (down - 0.5f) * place.Side) + place.Up * part.Long * (0.5f - down);
                deep[i, j] = float.NaN;
                if (!under.Cast(flat[i, j] + place.Out * Far, -place.Out, Reach(body, flat[i, j]), null, out on[i, j], out free[i, j], place.Middle.Y > body.NeckBase)) continue;
                (deep[i, j], any) = (Vector3.Dot(on[i, j].At - flat[i, j], place.Out), true);
            }
        if (!any) return;
        Fill(deep, on, free, across, downs);
        // Pulled straight, it goes from one high place to the next.
        float straight = Math.Clamp(part.Smooth, 0f, 1f);
        if (straight > 0f)
        {
            for (int i = 0; i <= across; i++) Span(downs, j => Even(j, downs), j => deep[i, j], (j, to) => deep[i, j] = float.Lerp(deep[i, j], to, straight));
            for (int j = 0; j <= downs; j++) Span(across, i => Even(i, across), i => deep[i, j], (i, to) => deep[i, j] = float.Lerp(deep[i, j], to, straight));
        }

        var made = new int[across + 1, downs + 1];
        float lift = part.Loose + part.Thickness, full = float.Lerp(8f, 2f, Math.Clamp(part.Round, 0f, 1f));
        float flap = Math.Clamp(part.Flap, 0f, 1f);
        for (int j = 0; j <= downs; j++)
            for (int i = 0; i <= across; i++)
            {
                float downT = Even(j, downs);
                float side = MathF.Abs(Even(i, across) * 2f - 1f), down = MathF.Abs(downT * 2f - 1f);
                float puff = part.Bulge * (1f - MathF.Pow(side, full)) * (1f - MathF.Pow(down, full));
                // Free-hanging coat flaps (trench coat storm flaps, back yokes, pocket flaps) stay pinned at the top and billow out toward the bottom!
                float flapLift = flap * 0.014f * downT * downT;
                float vertFree = MathF.Max(free[i, j], flap * downT * downT * 0.92f);
                made[i, j] = sheet.Add(flat[i, j] + place.Out * (deep[i, j] + lift + puff + flapLift), on[i, j], vertFree);
            }
        for (int j = 0; j < downs; j++)
            for (int i = 0; i < across; i++) sheet.Quad(made[i, j + 1], made[i + 1, j + 1], made[i + 1, j], made[i, j]);
        // Pressed on, its edge goes down to what it lies on. Hanging free (or a flap), it has a back.
        bool hangs = straight > 0.5f || flap > 0.05f;
        sheet.Close(hangs, hangs ? null : _ => lift + 0.001f);
    }

    /// <summary>What sticks out past the body goes on as far out as the nearest place that lies on something (O(N) multi-source BFS).</summary>
    private static void Fill(float[,] deep, SkinPoint[,] on, float[,] free, int across, int downs)
    {
        var queue = new Queue<(int I, int J)>((across + 1) * (downs + 1));
        for (int i = 0; i <= across; i++)
            for (int j = 0; j <= downs; j++)
                if (!float.IsNaN(deep[i, j])) queue.Enqueue((i, j));
        if (queue.Count == 0) return;

        ReadOnlySpan<(int Di, int Dj)> dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];
        while (queue.Count > 0)
        {
            var (ci, cj) = queue.Dequeue();
            for (int d = 0; d < dirs.Length; d++)
            {
                int ni = ci + dirs[d].Di, nj = cj + dirs[d].Dj;
                if ((uint)ni > (uint)across || (uint)nj > (uint)downs || !float.IsNaN(deep[ni, nj])) continue;
                (deep[ni, nj], on[ni, nj], free[ni, nj]) = (deep[ci, cj], on[ci, cj], free[ci, cj]);
                queue.Enqueue((ni, nj));
            }
        }
    }

    /// <summary>A line over the highest points of another.</summary>
    private static void Span(int last, Func<int, float> at, Func<int, float> high, Action<int, float> put)
    {
        var top = new List<int>();
        for (int i = 0; i <= last; i++)
        {
            while (top.Count >= 2 && (high(top[^1]) - high(top[^2])) * (at(i) - at(top[^2])) <= (high(i) - high(top[^2])) * (at(top[^1]) - at(top[^2]))) top.RemoveAt(top.Count - 1);
            top.Add(i);
        }
        var found = new float[last + 1];
        for (int k = 0; k + 1 < top.Count; k++)
            for (int i = top[k]; i <= top[k + 1]; i++) found[i] = float.Lerp(high(top[k]), high(top[k + 1]), (at(i) - at(top[k])) / MathF.Max(1e-6f, at(top[k + 1]) - at(top[k])));
        for (int i = 0; i <= last; i++) put(i, found[i]);
    }
}

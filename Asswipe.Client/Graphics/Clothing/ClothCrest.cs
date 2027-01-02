using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>Makes a crest: a comb in an arc over the head, on top of whatever is there, and a holder under it if there is a gap. With hair (<see cref="ClothHair"/>) the comb is only what fills the middle of it.</summary>
public static class ClothCrest
{
    private const float Degrees = 3f;
    private const int Rows = 4;

    /// <summary>The line that a crest stands on.</summary>
    /// <param name="Ways">Which way is up at each step along it, from <paramref name="Middle"/>, and <paramref name="Far"/> how far off it is.</param>
    public readonly record struct Arc(Vector3 Middle, Vector3 Side, Vector3[] Ways, float[] Far)
    {
        /// <param name="along">0 where it begins, 1 where it ends.</param>
        public (Vector3 Way, float Far) At(float along)
        {
            float s = Math.Clamp(along, 0f, 1f) * (Ways.Length - 1);
            int i = Math.Min((int)s, Ways.Length - 2);
            return (Vector3.Normalize(Vector3.Lerp(Ways[i], Ways[i + 1], s - i)), float.Lerp(Far[i], Far[i + 1], s - i));
        }
    }

    public static Arc ArcOf(ClothBody body, SoftPart part, ClothSurface under)
    {
        var middle = body.HeadMiddle with { Y = body.HeadLow.Y + 0.02f };
        float turned = part.CrestTurn * MathF.PI / 180f, from = MathF.Min(part.CrestFrom, part.CrestTo), to = MathF.Max(part.CrestFrom, part.CrestTo);
        var ahead = new Vector3(MathF.Sin(turned), 0f, MathF.Cos(turned));
        var side = Vector3.Cross(Vector3.UnitY, ahead);
        int steps = Math.Max(4, (int)MathF.Ceiling((to - from) / Degrees));
        var ways = new Vector3[steps + 1];
        var far = new float[steps + 1];
        for (int s = 0; s <= steps; s++)
        {
            float a = (from + (to - from) * s / steps) * MathF.PI / 180f;
            ways[s] = ahead * MathF.Cos(a) + Vector3.UnitY * MathF.Sin(a);
            far[s] = under.Cast(middle + ways[s] * 0.6f, -ways[s], 0.6f, null, out var on, out _) ? Vector3.Dot(on.At - middle, ways[s]) : 0f;
        }
        // It stands on a smooth line, and behind the head it goes on past where there is nothing.
        for (int s = 1; s <= steps; s++) if (far[s] <= 0f) far[s] = far[s - 1];
        for (int s = steps - 1; s >= 0; s--) if (far[s] <= 0f) far[s] = far[s + 1];
        for (int pass = 0; pass < 6; pass++)
            for (int s = 1; s < steps; s++) far[s] = MathF.Max(far[s], (far[s - 1] + far[s + 1]) * 0.5f);

        return new Arc(middle, side, ways, far);
    }

    public static MeshData Build(ClothBody body, SoftPart part, ClothSurface under)
    {
        var sheet = new ClothSheet(body, part);
        var (middle, side, ways, far) = ArcOf(body, part, under);
        int steps = ways.Length - 1;
        var pull = body.Only(body.Fit.Head);
        bool hair = part.Hair > 0f;
        Comb(part.CrestGap, part.CrestHeight * (hair ? 0.55f : 1f), part.CrestWidth * (hair ? 0.55f : 1f), true);
        if (part.CrestGap > 0.004f) Comb(-0.004f, part.CrestGap + 0.004f, part.CrestWidth * 0.45f, false);
        return sheet.Done();

        void Comb(float low, float high, float wide, bool comb)
        {
            // Round the outline of a slice: up one side, over, and down the other.
            int ring = Rows * 2 + 2;
            var made = new int[steps + 1, ring];
            for (int s = 0; s <= steps; s++)
            {
                float along = s / (float)steps, ends = MathF.Min(1f, MathF.Min(along, 1f - along) * 8f);
                float tall = high * (comb ? 0.72f + 0.28f * MathF.Sqrt(ends) : 1f);
                for (int k = 0; k < ring; k++)
                {
                    bool left = k > Rows;
                    float up = (left ? ring - 1 - k : k) / (float)Rows;
                    float half = wide * 0.5f * (comb ? (0.75f + 0.25f * up) * (1f - 0.35f * MathF.Pow(up, 6f)) : 1f);
                    var at = middle + ways[s] * (far[s] + low + tall * up) + side * (left ? -half : half);
                    made[s, k] = sheet.Add(at, new SkinPoint(at, side * (left ? -1f : 1f), pull, 0f, 0f, 0f, 0f, 1f));
                }
            }
            for (int s = 0; s < steps; s++)
                for (int k = 0; k + 1 < ring; k++) sheet.Quad(made[s, k], made[s + 1, k], made[s + 1, k + 1], made[s, k + 1]);
            for (int k = 0; k < Rows; k++)
            {
                sheet.Quad(made[0, k], made[0, k + 1], made[0, ring - 2 - k], made[0, ring - 1 - k]);
                sheet.Quad(made[steps, k], made[steps, ring - 1 - k], made[steps, ring - 2 - k], made[steps, k + 1]);
            }
            sheet.Close(inside: false, _ => 0.001f);
        }
    }
}

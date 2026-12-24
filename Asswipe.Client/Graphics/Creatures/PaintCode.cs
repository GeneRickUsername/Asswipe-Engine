using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>
/// How the paint of a creature gets to the shader (PaintedSkin in gbuffer.frag). The color goes on the points of the skin, so it
/// fades from one part to the next. The pattern goes with each triangle, in <see cref="Vertex.UV1"/>.Y, as a whole number:
/// bit 23 is set on painted skin, 21-22 the pattern, 12-20 its size, 0-11 its color. <see cref="Vertex.Color"/>.W is how strong it is.
/// </summary>
public static class PaintCode
{
    private const int Painted = 1 << 23, SizeSteps = 511, ColorSteps = 15;
    public const float LeastSize = 0.01f, MostSize = 0.5f;
    /// <summary>The share a part has of the skin where it was cut. From here on the pattern gets stronger.</summary>
    private const float ShareAtCut = 0.675f;

    /// <summary>Of skin that has no pattern of its own: between two parts.</summary>
    public const float Plain = Painted;

    public static float Of(CreaturePaint paint)
    {
        float size = MathF.Log(Math.Clamp(paint.PatternSize, LeastSize, MostSize) / LeastSize) / MathF.Log(MostSize / LeastSize);
        // Darker steps are finer, as the eye sees them.
        int Step(float c) => (int)MathF.Round(MathF.Sqrt(Math.Clamp(c, 0f, 1f)) * ColorSteps);
        var c = paint.PatternColor;
        return Painted | (int)paint.Pattern << 21 | (int)MathF.Round(size * SizeSteps) << 12 | Step(c.X) << 8 | Step(c.Y) << 4 | Step(c.Z);
    }

    /// <summary>The color of a point of the skin, from what each part has of it.</summary>
    /// <param name="paintOf">The paint of the part that a bone came with.</param>
    public static Vector4 At(BoneShares bones, Func<int, (int Part, CreaturePaint Paint)> paintOf)
    {
        var color = Vector3.Zero;
        float all = 0f, most = 0f;
        for (int i = 0; i < 4; i++)
        {
            float share = bones.Weights[i];
            if (share <= 0f) continue;
            var (part, paint) = paintOf((int)bones.Bones[i]);
            float ofPart = 0f;
            for (int k = 0; k < 4; k++) if (bones.Weights[k] > 0f && paintOf((int)bones.Bones[k]).Part == part) ofPart += bones.Weights[k];
            color += Vector3.Clamp(paint.Color, Vector3.Zero, Vector3.One) * share;
            (all, most) = (all + share, MathF.Max(most, ofPart));
        }
        return all > 0f ? new Vector4(color / all, Math.Clamp((most / all - ShareAtCut) / (1f - ShareAtCut), 0f, 1f)) : Vector4.One;
    }
}

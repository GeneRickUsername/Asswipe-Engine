using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Shared.Prototypes.Spills;

namespace Asswipe.Client.Graphics.Globs;

/// <summary>
/// The field that turns patches into one skin: Assets/Shaders/glob.glsl in C#, for tests and for sizing the patches. Every
/// patch adds (1 - d²/R²)² up to its reach R, and the skin is where the sum crosses <see cref="SpillLookPrototype.Skin"/>.
/// </summary>
public static class GlobField
{
    /// <summary>What the field is at a point: the sum, how high the liquid stands over the patch's surface (m), and whether
    /// this patch has the largest share of its surface and so draws the point.</summary>
    public readonly record struct Sample(float Total, float Level, bool Mine);

    /// <summary>How far the field of a lone patch must reach for its skin to lie at <paramref name="radius"/>.</summary>
    public static float Reach(float radius, SpillLookPrototype look) => radius / MathF.Sqrt(1f - MathF.Sqrt(look.Skin));

    public static float Share(Vector3 away, float reach)
    {
        float k = MathF.Max(0f, 1f - away.LengthSquared() / (reach * reach));
        return k * k;
    }

    /// <summary>The numbers the shaders get (skin and look in glob.glsl).</summary>
    public static (Vector4 Skin, Vector4 Look) Constants(SpillLookPrototype look) => (
        new Vector4(look.Skin, look.FullAt, look.Ragged, look.Rim),
        new Vector4(look.Lift, look.Murk, MathF.Cos(look.SameAngle * MathF.PI / 180f), look.SameHeight));

    public static bool SameSurface(in GpuPuddle a, in GpuPuddle b, in Vector4 look) =>
        Vector3.Dot(a.Normal, b.Normal) >= look.Z && MathF.Abs(Vector3.Dot(b.Center - a.Center, a.Normal)) <= look.W;

    /// <summary>The field at a point on the surface of patch <paramref name="i"/>.</summary>
    public static Sample At(ReadOnlySpan<GpuPuddle> puddles, int i, Vector3 p, in Vector4 look)
    {
        ref readonly var me = ref puddles[i];
        float own = Share(p - me.Center, me.Reach), total = own, even = own, level = own * me.Depth;
        bool mine = own > 0f;
        for (int k = 0; k < GpuPuddle.NearSteps.Count && me.Near[k] is var step && step != 0; k++)
        {
            ref readonly var other = ref puddles[i + step];
            Vector3 d = p - other.Center;
            bool same = SameSurface(me, other, look);
            if (same) d -= me.Normal * Vector3.Dot(d, me.Normal);
            float w = Share(d, other.Reach);
            if (w <= 0f) continue;
            total += w;
            if (!same) continue;
            even += w;
            level += w * (other.Depth + Vector3.Dot(other.Center - me.Center, me.Normal));
            if (w > own || (w == own && step < 0)) mine = false;
        }
        return new Sample(total, even > 0f ? level / even : 0f, mine);
    }

    /// <summary>How far the skin has risen (0..1): a rounded rim, then flat.</summary>
    public static float Rise(float total, in Vector4 skin)
    {
        float s = Math.Clamp((total - skin.X) / (skin.Y - skin.X), 0f, 1f);
        return MathF.Sqrt(MathF.Max(0f, 1f - (1f - s) * (1f - s)));
    }
}

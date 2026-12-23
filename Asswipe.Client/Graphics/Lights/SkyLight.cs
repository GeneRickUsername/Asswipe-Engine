using System.Numerics;
using Asswipe.Client.Graphics.Passes;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>The light of the whole sky as one color, for what is lit by it.</summary>
/// <param name="Radiance">Of the sky overhead.</param>
/// <param name="SunShare">What the air leaves of the sunlight.</param>
public readonly record struct SkyLight(Vector3 Radiance, Vector3 SunShare)
{
    /// <summary>For maps that say nothing about their sky.</summary>
    public static readonly SkyLight Plain = new(new Vector3(0.45f, 0.55f, 0.75f), Vector3.One);

    /// <summary>What the stars give.</summary>
    private static readonly Vector3 Night = new(0.0015f, 0.002f, 0.003f);
    /// <summary>High air is still in the sun after it has set: how far (sine) under the horizon it may be, and for how long it fades.</summary>
    private const float Dusk = 0.12f;
    /// <summary>How much of the light comes from air that is itself lit by the sky.</summary>
    private const float Again = 0.6f;
    /// <summary>The sky is thicker, and so brighter, everywhere else than straight up.</summary>
    private const float Whole = 5f;
    private const int Steps = 40;

    public static SkyLight Of(SkyView? air, SpaceView? space)
    {
        if (air is not { } sky) return space == null ? Plain : new SkyLight(Night, Vector3.One);
        var optics = sky.Air;
        float r = MathF.Max(sky.Camera.Length(), optics.Ground + 1f);
        float sine = Vector3.Dot(sky.SunDirection, sky.Camera / r);
        // Straight up from here: what this air scatters.
        Vector3 up = optics.Transmittance(r, 1f, Steps), scatters = Vector3.One - up;
        Vector3 high = optics.Transmittance(r, MathF.Max(sine + Dusk, 0.01f), Steps) * Math.Clamp((sine + Dusk) / Dusk, 0f, 1f);
        Vector3 once = sky.SunLight / (4f * MathF.PI) * scatters * high * Whole;
        Vector3 radiance = once + scatters * Again * (once.X + once.Y + once.Z) / 3f;

        float edge = -MathF.Sqrt(MathF.Max(0f, (r - optics.Ground) * (r + optics.Ground))) / r;
        Vector3 share = optics.Transmittance(r, MathF.Max(sine, edge), Steps) * Math.Clamp((sine - edge) / 0.0093f + 0.5f, 0f, 1f);
        return new SkyLight(radiance + Night, share);
    }

    /// <summary>It looks different enough to be worth tracing again.</summary>
    public bool Differs(in SkyLight other, float share)
    {
        Vector3 off = Vector3.Abs(Radiance - other.Radiance), all = Vector3.Max(Radiance, other.Radiance) * share + new Vector3(1e-3f);
        return off.X > all.X || off.Y > all.Y || off.Z > all.Z;
    }
}

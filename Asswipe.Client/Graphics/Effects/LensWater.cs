using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Effects;

/// <summary>The water the camera is in, and what is left of it on the lens (the end of EffectView in view.glsl).</summary>
/// <param name="Murk">The light that deep water throws at the camera, w how much of it a metre adds.</param>
/// <param name="Absorbs">What a metre of water takes of each colour, w how wet the lens is.</param>
/// <param name="Up">Away from the planet, w how high the camera is over the water (m).</param>
/// <param name="Drops">x seconds since it came out, y how much drops bend light (share of the picture's height), z drops across the picture's height.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct LensWater(Vector4 Murk, Vector4 Absorbs, Vector4 Up, Vector4 Drops)
{
    /// <summary>No sea anywhere near.</summary>
    public static readonly LensWater None = new(default, default, new Vector4(0f, 1f, 0f, 1e6f), default);
}

/// <summary>How wet the lens is: soaked when it comes out of the water, and then dry after a while.</summary>
public sealed class WetLens
{
    /// <summary>A camera that goes further than this in a frame (m) was cut to another place, and didn't swim there.</summary>
    private const double Cut = 10;

    private bool _under;

    /// <summary>1 when it has just come out, 0 when it is dry.</summary>
    public float Wet { get; private set; }
    /// <summary>Seconds since it came out.</summary>
    public float Since { get; private set; }

    /// <param name="over">How high it is over the water (m).</param>
    /// <param name="moved">How far it went since the last frame (m).</param>
    /// <param name="dries">Seconds until it is dry.</param>
    public void Step(float deltaTime, float over, double moved, float dries)
    {
        bool under = over < 0f;
        if (moved > Cut) (_under, Wet) = (false, 0f);
        else if (under) Wet = 0f;
        else if (_under) (Wet, Since) = (1f, 0f);
        else (Wet, Since) = (MathF.Max(Wet - deltaTime / MathF.Max(dries, 0.01f), 0f), Since + deltaTime);
        _under = under;
    }
}

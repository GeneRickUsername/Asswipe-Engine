using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Effects;

/// <summary>The water the camera is in, and what is left of it on the lens (the end of EffectView in view.glsl).</summary>
/// <param name="Murk">The light of the murk right under the surface, w how much of it a metre adds.</param>
/// <param name="Absorbs">What a metre of water takes of each colour, w how wet the lens is.</param>
/// <param name="Up">Away from the planet, w how high the camera is over the water (m).</param>
/// <param name="Drops">x how much is left of the sheet that runs off, y how much drops bend light (share of the picture's height), z drops across the picture's height, w how far the sheet ran (heights).</param>
/// <param name="Runs">xy the way water runs across the picture.</param>
/// <param name="Running">The drops that run.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct LensWater(Vector4 Murk, Vector4 Absorbs, Vector4 Up, Vector4 Drops, Vector4 Runs, RunningDrops Running)
{
    /// <summary>No sea anywhere near.</summary>
    public static readonly LensWater None = new(default, default, new Vector4(0f, 1f, 0f, 1e6f), default, new Vector4(0f, 1f, 0f, 0f), default);
}

/// <summary>How wet the lens is: soaked when it comes out of the water, and then dry after a while.</summary>
public sealed class WetLens
{
    /// <summary>A camera that goes further than this in a frame (m) was cut to another place, and didn't swim there.</summary>
    private const double Cut = 10;

    private bool _under;

    /// <summary>1 when it has just come out, 0 when it is dry.</summary>
    public float Wet { get; private set; }
    /// <summary>What runs over it.</summary>
    public LensDrops Drops { get; } = new();

    /// <param name="over">How high it is over the water (m).</param>
    /// <param name="moved">How far it went since the last frame (m).</param>
    /// <param name="dries">Seconds until it is dry.</param>
    /// <param name="pull">How gravity pulls across the picture (<see cref="LensDrops.Across"/>).</param>
    /// <param name="aspect">How many heights the picture is wide.</param>
    public void Step(float deltaTime, float over, double moved, float dries, Vector2 pull, float aspect)
    {
        bool under = over < 0f;
        if (moved > Cut) (_under, Wet) = (false, 0f);
        else if (under) Wet = 0f;
        else if (_under)
        {
            Wet = 1f;
            Drops.Soak(aspect);
        }
        else Wet = MathF.Max(Wet - deltaTime / MathF.Max(dries, 0.01f), 0f);
        Drops.Step(deltaTime, pull, Wet, aspect);
        _under = under;
    }
}

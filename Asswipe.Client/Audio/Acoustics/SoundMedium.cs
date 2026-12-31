using System.Numerics;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>What the water does to a sound between where it is made and an ear: all of the way in it, across its surface, or none.</summary>
/// <param name="Gain">Amplitude [low, mid, high] that is left.</param>
/// <param name="Shared">How much of the way (0..1) is in water at both ends.</param>
/// <param name="Sides">How much of a side sounds still have (1 is all of it).</param>
public readonly record struct SoundMedium(Vector3 Gain, float Shared, float Sides)
{
    public static readonly SoundMedium Air = new(Vector3.One, 0f, 1f);

    /// <param name="ear">How much of the listener is under water (0..1).</param>
    /// <param name="source">How much of the sound is.</param>
    public static SoundMedium Between(AcousticsPrototype settings, float ear, float source)
    {
        if (ear <= 0f && source <= 0f) return Air;
        float crosses = ear * (1f - source) + source * (1f - ear);
        return new(AcousticSolver.FromDb(-(settings.SurfaceLoss * crosses + settings.WaterHearing * ear)), ear * source, float.Lerp(1f, settings.WaterSides, ear));
    }

    /// <summary>What an arrival is worth after that. Water carries sounds farther than air does, but none gets louder than at its source.</summary>
    public Vector3 Heard(AcousticsPrototype settings, Vector3 gain, float metres)
    {
        if (Shared <= 0f) return gain * Gain;
        Vector3 air = AcousticSolver.AirGain(settings, -metres * Shared); // water takes next to nothing on the way
        Vector3 carried = Vector3.Min(gain * air * float.Lerp(1f, settings.WaterCarry, Shared), Vector3.Max(gain, Vector3.One));
        return carried * Gain;
    }

    /// <summary>How fast it goes (m/s).</summary>
    public float Speed(AcousticsPrototype settings) => float.Lerp(settings.SpeedOfSound, settings.WaterSpeed, Shared);
}

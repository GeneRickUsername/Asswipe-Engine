namespace Asswipe.Shared.Prototypes.Audio;

public enum ToneWave : byte { Sine = 0, Triangle, Square, Saw }

/// <summary>An oscillator that can sweep and wobble: thumps, hums, beeps.</summary>
public sealed class ToneLayer : SynthLayer
{
    public ToneWave Wave;
    /// <summary>Hz.</summary>
    public float Frequency = 440f;
    /// <summary>Hz the pitch slides to over <see cref="SweepTime"/>; 0 stays put.</summary>
    public float EndFrequency;
    public float SweepTime = 0.1f;
    /// <summary>Pitch wobble: times per second, and how far as a share of the pitch.</summary>
    public float VibratoRate;
    public float VibratoDepth;
}

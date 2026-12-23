namespace Asswipe.Shared.Prototypes.Audio;

public enum NoiseFilter : byte { Lowpass = 0, Bandpass, Highpass }

/// <summary>Filtered white noise: blasts, whooshes, scuffs, air.</summary>
public sealed class NoiseLayer : SynthLayer
{
    public NoiseFilter Filter;
    /// <summary>Hz.</summary>
    public float Cutoff = 2000f;
    /// <summary>Hz the cutoff slides to over <see cref="SweepTime"/>; 0 stays put.</summary>
    public float EndCutoff;
    public float SweepTime = 0.1f;
    /// <summary>Above about 1 the filter starts to ring at the cutoff.</summary>
    public float Resonance = 0.7f;
}

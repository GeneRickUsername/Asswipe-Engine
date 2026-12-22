namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>A scatter of tiny chirps: wet flesh, gravel, crackle, dripping.</summary>
public sealed class GrainLayer : SynthLayer
{
    /// <summary>Chirps per second.</summary>
    public float Rate = 60f;
    /// <summary>Hz, picked at random per chirp.</summary>
    public float MinFrequency = 300f;
    public float MaxFrequency = 1200f;
    /// <summary>Each chirp slides to this multiple of its pitch (above 1 = a bubble, below 1 = a plop).</summary>
    public float Slide = 1.5f;
    /// <summary>Seconds one chirp lasts.</summary>
    public float GrainLength = 0.02f;
}

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>A scatter of tiny bursts of noise, each in a band of its own: gravel, dry leaves, snow, grit. Unlike a <see cref="GrainLayer"/> nothing in it has a note.</summary>
public sealed class CrunchLayer : SynthLayer
{
    /// <summary>Bursts per second.</summary>
    public float Rate = 300f;
    /// <summary>Hz the band of a burst is around, picked at random.</summary>
    public float MinFrequency = 700f;
    public float MaxFrequency = 5000f;
    /// <summary>How narrow the bands are.</summary>
    public float Resonance = 1f;
    /// <summary>Seconds a burst takes to fall by 60 dB.</summary>
    public float GrainLength = 0.012f;
    /// <summary>1: bursts of all strengths are as common. More: most are weak, and a few stand out.</summary>
    public float Roughness = 2f;
}

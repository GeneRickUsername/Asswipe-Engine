namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>A synthesised layer shaped by an envelope: rise, hold, then an exponential fall. In a looping sound it holds until stopped.</summary>
public abstract class SynthLayer : SoundLayer
{
    /// <summary>Seconds to rise to full.</summary>
    public float Attack = 0.001f;
    /// <summary>Seconds at full.</summary>
    public float Hold;
    /// <summary>Seconds to fall by 60 dB, where the layer ends.</summary>
    public float Decay = 0.2f;
}

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>One way a struck object rings.</summary>
public sealed class SoundMode
{
    /// <summary>Hz.</summary>
    public float Frequency = 440f;
    public float Gain = 1f;
    /// <summary>Seconds to fall by 60 dB.</summary>
    public float Decay = 0.5f;
}

/// <summary>A struck object: its modes ring together and die at their own rates. Long modes read as metal, short ones as wood or stone.</summary>
public sealed class ModalLayer : SoundLayer
{
    public List<SoundMode> Modes = new();
    /// <summary>Each strike moves every mode's pitch and gain by up to this share: hitting it in a different place.</summary>
    public float Jitter = 0.03f;
}

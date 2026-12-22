using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Voice;

/// <summary>Tells talking from background noise: open once the level is well over the quietest it has been lately.</summary>
public sealed class VoiceGate
{
    private const float FrameTime = (float)VoiceFrame.Samples / AudioFormat.SampleRate;

    private readonly VoiceChatPrototype _tuning;
    private float _hold;

    public bool Open { get; private set; }
    /// <summary>The background, in dB.</summary>
    public float Noise { get; private set; }

    public VoiceGate(VoiceChatPrototype tuning) => _tuning = tuning;

    /// <param name="level">RMS of the next frame, in dB.</param>
    public bool Next(float level)
    {
        Noise = MathF.Max(MathF.Min(level, Noise + _tuning.NoiseRise * FrameTime), _tuning.MinLevel - _tuning.OpenAbove);
        float over = level - Noise;
        if (over >= (Open ? _tuning.CloseAbove : _tuning.OpenAbove))
        {
            Open = true;
            _hold = _tuning.Hold;
        }
        else if ((_hold -= FrameTime) <= 0f) Open = false;
        return Open;
    }

    public static float LevelOf(ReadOnlySpan<float> samples)
    {
        float sum = 0f;
        foreach (float s in samples) sum += s * s;
        return 10f * MathF.Log10(sum / Math.Max(1, samples.Length) + 1e-10f);
    }
}

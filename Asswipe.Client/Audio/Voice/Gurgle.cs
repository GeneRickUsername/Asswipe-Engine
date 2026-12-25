using Asswipe.Client.Audio.Synth;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Voice;

/// <summary>Makes speech sound as if it comes through water: dull, wobbling, and with bubbles for as long as there is a voice.</summary>
public sealed class Gurgle
{
    /// <summary>How fast the bubbles follow how loud the voice is (Hz), and how much of the voice's level they are at full.</summary>
    private const float Follows = 15f, Bubbling = 0.6f;

    private readonly VoiceChatPrototype _tuning;
    private readonly GrainGenerator _bubbles;
    private readonly Random _random = new(1);
    private readonly float[] _bubble = new float[1];
    private float _low, _lower, _loud, _wet, _from = 1f, _to = 1f, _way = 1f;

    public Gurgle(VoiceChatPrototype tuning)
    {
        _tuning = tuning;
        _bubbles = new GrainGenerator(tuning.GurgleBubbles, 1f, 1f, true, new Random(2));
    }

    /// <param name="wet">Whether the mouth is under water. It fades over.</param>
    public float Next(float sample, bool wet)
    {
        _wet = Math.Clamp(_wet + (wet ? 1f : -1f) / (0.05f * AudioFormat.SampleRate), 0f, 1f);
        if (_wet <= 0f) return sample;
        // Bubbles pass the mouth at uneven moments and open and close it.
        _way += _tuning.GurgleRate / AudioFormat.SampleRate;
        if (_way >= 1f) (_from, _to, _way) = (_to, 1f - _tuning.GurgleDepth * _random.NextSingle(), 0f);
        float open = float.Lerp(_from, _to, _way * _way * (3f - 2f * _way));
        float step = 1f - MathF.Exp(-MathF.Tau * _tuning.GurgleCutoff * open / AudioFormat.SampleRate);
        _low += step * (sample - _low);
        _lower += step * (_low - _lower);
        _loud += MathF.Tau * Follows / AudioFormat.SampleRate * (MathF.Abs(sample) - _loud);
        _bubble[0] = 0f;
        _bubbles.Render(_bubble);
        return float.Lerp(sample, _lower * open + _bubble[0] * _loud * Bubbling, _wet);
    }
}

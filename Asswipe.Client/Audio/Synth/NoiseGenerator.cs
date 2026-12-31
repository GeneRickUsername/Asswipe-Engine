using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Synth;

/// <summary>Plays a <see cref="NoiseLayer"/>: white noise through a state-variable filter whose cutoff can slide.</summary>
public sealed class NoiseGenerator : ISoundGenerator
{
    /// <summary>Samples between cutoff updates.</summary>
    private const int Control = 32;
    private const float MaxCutoff = AudioFormat.SampleRate * 0.45f, MinCutoff = 20f;

    private readonly NoiseLayer _layer;
    private readonly Random _random;
    private readonly float _gain, _start, _ratio, _sweepStep, _damping;
    private Envelope _envelope;
    private float _sweep, _a, _b, _c, _s1, _s2;
    private int _untilControl;

    public NoiseGenerator(NoiseLayer layer, float gain, float pitch, bool sustain, Random random)
    {
        _layer = layer;
        _gain = gain;
        _random = random;
        _start = MathF.Max(layer.Cutoff * pitch, MinCutoff);
        _ratio = layer.EndCutoff > 0f ? MathF.Max(layer.EndCutoff * pitch, MinCutoff) / _start : 1f;
        _sweepStep = Control / MathF.Max(1f, layer.SweepTime * AudioFormat.SampleRate);
        _damping = 1f / MathF.Max(layer.Resonance, 0.1f);
        _envelope = new Envelope(layer, sustain);
    }

    public bool Render(Span<float> output)
    {
        for (int i = 0; i < output.Length && !_envelope.Finished; i++)
        {
            if (_untilControl-- <= 0)
            {
                Tune();
                _untilControl = Control - 1;
            }
            float x = _random.NextSingle() * 2f - 1f;
            // Simper's trapezoidal state-variable filter: stays stable while the cutoff moves.
            float v3 = x - _s2, band = _a * _s1 + _b * v3, low = _s2 + _b * _s1 + _c * v3;
            _s1 = 2f * band - _s1;
            _s2 = 2f * low - _s2;
            float y = _layer.Filter switch
            {
                NoiseFilter.Bandpass => band * _damping,
                NoiseFilter.Highpass => x - _damping * band - low,
                _ => low,
            };
            output[i] += y * _envelope.Next() * _gain;
        }
        return !_envelope.Finished;
    }

    private void Tune()
    {
        float cutoff = Math.Clamp(_start * MathF.Pow(_ratio, _sweep), MinCutoff, MaxCutoff);
        _sweep = MathF.Min(1f, _sweep + _sweepStep);
        float g = MathF.Tan(MathF.PI * cutoff / AudioFormat.SampleRate);
        _a = 1f / (1f + g * (g + _damping));
        _b = g * _a;
        _c = g * _b;
    }
}

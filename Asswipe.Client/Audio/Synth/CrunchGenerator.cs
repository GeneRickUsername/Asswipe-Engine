using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Synth;

/// <summary>Plays a <see cref="CrunchLayer"/>: bursts of filtered noise at random moments.</summary>
public sealed class CrunchGenerator : ISoundGenerator
{
    private struct Grain
    {
        public float Level, A, B, C, S1, S2;
        public bool Active;
    }

    private const int MaxGrains = 24;
    private const float End = 0.001f, MaxBand = AudioFormat.SampleRate * 0.45f;

    private readonly CrunchLayer _layer;
    private readonly Random _random;
    private readonly Grain[] _grains = new Grain[MaxGrains];
    private readonly float _gain, _pitch, _chance, _fall, _damping;
    private Envelope _envelope;
    private int _next;

    public CrunchGenerator(CrunchLayer layer, float gain, float pitch, bool sustain, Random random)
    {
        (_layer, _gain, _pitch, _random) = (layer, gain, pitch, random);
        _chance = layer.Rate / AudioFormat.SampleRate;
        _fall = MathF.Pow(End, 1f / MathF.Max(8f, layer.GrainLength * AudioFormat.SampleRate));
        _damping = 1f / MathF.Max(layer.Resonance, 0.1f);
        _envelope = new Envelope(layer, sustain);
        Spawn(); // a short sound shouldn't come out silent by chance
    }

    public bool Render(Span<float> output)
    {
        for (int i = 0; i < output.Length && !_envelope.Finished; i++)
        {
            if (_random.NextSingle() < _chance) Spawn();
            float sum = 0f, x = _random.NextSingle() * 2f - 1f;
            for (int g = 0; g < MaxGrains; g++)
            {
                ref var grain = ref _grains[g];
                if (!grain.Active) continue;
                // As in NoiseGenerator.
                float v3 = x * grain.Level - grain.S2, band = grain.A * grain.S1 + grain.B * v3, low = grain.S2 + grain.B * grain.S1 + grain.C * v3;
                (grain.S1, grain.S2) = (2f * band - grain.S1, 2f * low - grain.S2);
                sum += band * _damping;
                if ((grain.Level *= _fall) < End * End) grain.Active = false;
            }
            output[i] += sum * _envelope.Next() * _gain;
        }
        return !_envelope.Finished;
    }

    /// <summary>With all of them busy the oldest gives way.</summary>
    private void Spawn()
    {
        float low = MathF.Max(_layer.MinFrequency, 20f), high = MathF.Max(_layer.MaxFrequency, low);
        float at = MathF.Min(low * MathF.Pow(high / low, _random.NextSingle()) * _pitch, MaxBand), g = MathF.Tan(MathF.PI * at / AudioFormat.SampleRate), a = 1f / (1f + g * (g + _damping));
        ref var grain = ref _grains[_next];
        _next = (_next + 1) % MaxGrains;
        // What rings on in its filter goes on in the new one, so that nothing clicks.
        (grain.Active, grain.Level, grain.A, grain.B, grain.C) = (true, 0.05f + 0.95f * MathF.Pow(_random.NextSingle(), MathF.Max(_layer.Roughness, 0.1f)), a, g * a, g * g * a);
    }
}

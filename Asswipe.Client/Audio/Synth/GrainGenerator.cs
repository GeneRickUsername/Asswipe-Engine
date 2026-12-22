using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Synth;

/// <summary>Plays a <see cref="GrainLayer"/>: short sliding chirps at random moments.</summary>
public sealed class GrainGenerator : ISoundGenerator
{
    private struct Grain
    {
        public int Age;
        public float Phase, Step, StepChange, Gain;
        public bool Active;
    }

    private const int MaxGrains = 12;

    private readonly GrainLayer _layer;
    private readonly Random _random;
    private readonly Grain[] _grains = new Grain[MaxGrains];
    private readonly float _gain, _pitch, _chance;
    private readonly int _length;
    private Envelope _envelope;

    public GrainGenerator(GrainLayer layer, float gain, float pitch, bool sustain, Random random)
    {
        _layer = layer;
        _random = random;
        _gain = gain;
        _pitch = pitch;
        _chance = layer.Rate / AudioFormat.SampleRate;
        _length = Math.Max(8, (int)(layer.GrainLength * AudioFormat.SampleRate));
        _envelope = new Envelope(layer, sustain);
        Spawn(); // a short sound shouldn't come out silent by chance
    }

    public bool Render(Span<float> output)
    {
        for (int i = 0; i < output.Length && !_envelope.Finished; i++)
        {
            if (_random.NextSingle() < _chance) Spawn();
            float sum = 0f;
            for (int g = 0; g < MaxGrains; g++)
            {
                ref var grain = ref _grains[g];
                if (!grain.Active) continue;
                float window = MathF.Sin(MathF.PI * grain.Age / _length);
                sum += MathF.Sin(MathF.Tau * grain.Phase) * window * grain.Gain;
                grain.Phase += grain.Step;
                grain.Phase -= MathF.Floor(grain.Phase);
                grain.Step += grain.StepChange;
                if (++grain.Age >= _length) grain.Active = false;
            }
            output[i] += sum * _envelope.Next() * _gain;
        }
        return !_envelope.Finished;
    }

    private void Spawn()
    {
        for (int g = 0; g < MaxGrains; g++)
        {
            if (_grains[g].Active) continue;
            float low = MathF.Max(_layer.MinFrequency, 1f), high = MathF.Max(_layer.MaxFrequency, low);
            float step = low * MathF.Pow(high / low, _random.NextSingle()) * _pitch / AudioFormat.SampleRate;
            _grains[g] = new Grain
            {
                Active = true,
                Step = step,
                StepChange = step * (_layer.Slide - 1f) / _length,
                Gain = 0.4f + 0.6f * _random.NextSingle(),
            };
            return;
        }
    }
}

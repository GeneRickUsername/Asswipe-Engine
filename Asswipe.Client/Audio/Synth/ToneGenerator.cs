using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Synth;

/// <summary>Plays a <see cref="ToneLayer"/>.</summary>
public sealed class ToneGenerator : ISoundGenerator
{
    private readonly ToneLayer _layer;
    private readonly float _gain, _start, _end, _sweepStep;
    private Envelope _envelope;
    private float _phase, _sweep, _wobble;

    public ToneGenerator(ToneLayer layer, float gain, float pitch, bool sustain)
    {
        _layer = layer;
        _gain = gain;
        _start = layer.Frequency * pitch;
        _end = (layer.EndFrequency > 0f ? layer.EndFrequency : layer.Frequency) * pitch;
        _sweepStep = 1f / MathF.Max(1f, layer.SweepTime * AudioFormat.SampleRate);
        _envelope = new Envelope(layer, sustain);
    }

    public bool Render(Span<float> output)
    {
        for (int i = 0; i < output.Length && !_envelope.Finished; i++)
        {
            output[i] += Shape(_phase) * _envelope.Next() * _gain;
            float hz = _start + (_end - _start) * _sweep;
            if (_layer.VibratoDepth > 0f)
            {
                hz *= 1f + _layer.VibratoDepth * MathF.Sin(MathF.Tau * _wobble);
                _wobble = Wrap(_wobble + _layer.VibratoRate / AudioFormat.SampleRate);
            }
            _phase = Wrap(_phase + hz / AudioFormat.SampleRate);
            _sweep = MathF.Min(1f, _sweep + _sweepStep);
        }
        return !_envelope.Finished;
    }

    private static float Wrap(float phase) => phase - MathF.Floor(phase);

    private float Shape(float phase) => _layer.Wave switch
    {
        ToneWave.Triangle => 1f - 4f * MathF.Abs(phase - 0.5f),
        ToneWave.Square => phase < 0.5f ? 1f : -1f,
        ToneWave.Saw => 2f * phase - 1f,
        _ => MathF.Sin(MathF.Tau * phase),
    };
}

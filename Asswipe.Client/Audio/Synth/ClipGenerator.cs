namespace Asswipe.Client.Audio.Synth;

/// <summary>Plays a recording at any speed.</summary>
public sealed class ClipGenerator : ISoundGenerator
{
    private readonly AudioClip _clip;
    private readonly float _gain;
    private readonly double _step;
    private readonly bool _loop;
    private double _at;

    public ClipGenerator(AudioClip clip, float gain, float pitch, bool loop)
    {
        _clip = clip;
        _gain = gain;
        _step = Math.Max(0.01, pitch) * clip.SampleRate / AudioFormat.SampleRate;
        _loop = loop;
    }

    public bool Render(Span<float> output)
    {
        var samples = _clip.Samples;
        if (samples.Length == 0) return false;
        for (int i = 0; i < output.Length; i++)
        {
            if (_at >= samples.Length)
            {
                if (!_loop) return false;
                _at %= samples.Length;
            }
            int whole = (int)_at;
            int next = whole + 1 < samples.Length ? whole + 1 : _loop ? 0 : whole;
            float part = (float)(_at - whole);
            output[i] += (samples[whole] + (samples[next] - samples[whole]) * part) * _gain;
            _at += _step;
        }
        return _loop || _at < samples.Length;
    }
}

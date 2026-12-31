using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Synth;

/// <summary>Rise, hold, exponential fall (<see cref="SynthLayer"/>), one sample at a time.</summary>
public struct Envelope
{
    /// <summary>60 dB down.</summary>
    private const float End = 0.001f;

    private readonly float _rise, _fall;
    private readonly bool _sustain;
    private int _hold;
    private float _level;
    private bool _risen;

    public bool Finished { get; private set; }

    public Envelope(SynthLayer layer, bool sustain)
    {
        _rise = 1f / MathF.Max(1f, layer.Attack * AudioFormat.SampleRate);
        _fall = MathF.Pow(End, 1f / MathF.Max(1f, layer.Decay * AudioFormat.SampleRate));
        _hold = (int)(layer.Hold * AudioFormat.SampleRate);
        _sustain = sustain;
        _level = 0f;
        _risen = false;
        Finished = false;
    }

    public float Next()
    {
        if (Finished) return 0f;
        if (!_risen)
        {
            _level += _rise;
            if (_level < 1f) return _level;
            _level = 1f;
            _risen = true;
        }
        else if (_sustain) return 1f;
        else if (_hold > 0) _hold--;
        else
        {
            _level *= _fall;
            if (_level < End) Finished = true;
        }
        return _level;
    }
}

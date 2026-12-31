namespace Asswipe.Client.Audio.Synth;

/// <summary>Plays another sound faster or slower, and changes its mind while it goes on: an engine that revs.</summary>
public sealed class RateGenerator(ISoundGenerator inner) : ISoundGenerator
{
    /// <summary>The slowest and fastest it can go.</summary>
    private const float Slowest = 0.05f, Fastest = 16f;

    private readonly float[] _buffer = new float[256];
    private int _at = 256;
    private float _between = 1f, _last, _next, _rate = 1f;
    private bool _goes = true;
    private volatile float _wanted = 1f;

    /// <summary>1 is as it was made. Set from any thread.</summary>
    public float Rate { get => _wanted; set => _wanted = float.IsFinite(value) ? Math.Clamp(value, Slowest, Fastest) : 1f; }

    public bool Render(Span<float> output)
    {
        float step = output.Length > 0 ? (_wanted - _rate) / output.Length : 0f;
        for (int i = 0; i < output.Length; i++)
        {
            _rate += step;
            for (; _between >= 1f; _between -= 1f) (_last, _next) = (_next, Read());
            output[i] += _last + (_next - _last) * _between;
            _between += _rate;
        }
        return _goes || _at < _buffer.Length;
    }

    private float Read()
    {
        if (_at >= _buffer.Length)
        {
            if (!_goes) return 0f;
            Array.Clear(_buffer);
            _goes = inner.Render(_buffer);
            _at = 0;
        }
        return _buffer[_at++];
    }
}

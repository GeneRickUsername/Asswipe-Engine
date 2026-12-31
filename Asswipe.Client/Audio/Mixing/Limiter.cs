namespace Asswipe.Client.Audio.Mixing;

/// <summary>Turns the whole mix down for a moment when it would clip, instead of letting it crackle.</summary>
public sealed class Limiter
{
    private const float Ceiling = 0.95f;
    /// <summary>Seconds to come back up.</summary>
    private const float Release = 0.25f;
    private static readonly float Recover = 1f - MathF.Exp(-1f / (Release * AudioFormat.SampleRate));

    private float _gain = 1f;

    public void Process(ref float left, ref float right)
    {
        _gain += (1f - _gain) * Recover;
        float peak = MathF.Max(MathF.Abs(left), MathF.Abs(right));
        if (peak * _gain > Ceiling) _gain = Ceiling / peak;
        left *= _gain;
        right *= _gain;
    }
}

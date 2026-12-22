using System.Numerics;

namespace Asswipe.Client.Audio.Mixing;

/// <summary>
/// The wash of echoes too many to follow one by one: eight delay lines feeding each other (a feedback delay network), each
/// losing just enough per pass to die in the time the traced room says, separately for lows, mids and highs.
/// </summary>
public sealed class LateReverb
{
    /// <summary>Samples, all prime so the lines never fall into step.</summary>
    private static readonly int[] Lengths = { 1433, 1783, 2003, 2281, 2633, 3049, 3511, 3923 };
    private const float MeanLength = 2577f;
    private const float MinDecay = 0.05f;
    /// <summary>Seconds the decay takes to follow a change of room.</summary>
    private const float FollowTime = 0.3f;

    private readonly float[][] _lines = Lengths.Select(n => new float[n]).ToArray();
    private readonly int[] _at = new int[Lengths.Length];
    private readonly BandSplit[] _bands = new BandSplit[Lengths.Length];
    private readonly Vector3[] _keep = new Vector3[Lengths.Length];
    private Vector3 _decay = new(MinDecay), _target = new(MinDecay);

    /// <summary>
    /// What the input must be scaled by so the whole tail carries the input's energy however long it is (a line that keeps g
    /// per pass adds up to 1 / (1 - g^2)). The tracer already worked out how much energy that should be.
    /// </summary>
    public Vector3 InputGain { get; private set; }

    public LateReverb() => Retune();

    /// <param name="decay">Seconds to fall by 60 dB [low, mid, high].</param>
    public void SetDecay(Vector3 decay) => _target = Vector3.Max(decay, new Vector3(MinDecay));

    private void Retune()
    {
        for (int i = 0; i < Lengths.Length; i++) _keep[i] = KeepOver(Lengths[i]);
        Vector3 keep = KeepOver(MeanLength);
        InputGain = Vector3.SquareRoot(Vector3.One - keep * keep);
    }

    /// <summary>Amplitude left after <paramref name="samples"/> at the current decay.</summary>
    private Vector3 KeepOver(float samples)
    {
        float seconds = samples / AudioFormat.SampleRate;
        return new Vector3(MathF.Pow(10f, -3f * seconds / _decay.X), MathF.Pow(10f, -3f * seconds / _decay.Y), MathF.Pow(10f, -3f * seconds / _decay.Z));
    }

    /// <summary>Adds the tail of <paramref name="input"/> (already scaled by <see cref="InputGain"/>) to both ears.</summary>
    public void Render(ReadOnlySpan<float> input, Span<float> left, Span<float> right)
    {
        _decay += (_target - _decay) * (1f - MathF.Exp(-input.Length / (FollowTime * AudioFormat.SampleRate)));
        Retune();

        int lines = Lengths.Length;
        float share = 1f / MathF.Sqrt(lines);
        Span<float> outs = stackalloc float[lines];
        for (int i = 0; i < input.Length; i++)
        {
            float sum = 0f, l = 0f, r = 0f;
            for (int j = 0; j < lines; j++)
            {
                float v = _lines[j][_at[j]];
                outs[j] = _bands[j].Apply(v, _keep[j]);
                sum += outs[j];
                // Half the lines per ear, with mixed signs, so the two sides are unrelated and it sounds wide.
                float signed = (j & 2) == 0 ? v : -v;
                if ((j & 1) == 0) l += signed; else r += signed;
            }
            left[i] += l;
            right[i] += r;
            // A Householder reflection: every line feeds every other and no energy is made or lost.
            float mix = sum * 2f / lines, x = input[i] * share;
            for (int j = 0; j < lines; j++)
            {
                _lines[j][_at[j]] = x + outs[j] - mix;
                if (++_at[j] == Lengths[j]) _at[j] = 0;
            }
        }
        for (int j = 0; j < lines; j++) _bands[j].Settle();
        // The lines themselves would fade into denormals too: a signal nobody can hear, alternating so it has no DC.
        for (int j = 0; j < lines; j++) _lines[j][_at[j]] += (j & 1) == 0 ? 1e-15f : -1e-15f;
    }
}

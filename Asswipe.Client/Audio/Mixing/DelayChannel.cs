using System.Numerics;

namespace Asswipe.Client.Audio.Mixing;

/// <summary>
/// Reads a voice's recent past at a moving distance back, weighed per band, and adds it to an output. Delay and gain glide
/// to where they are sent; a gliding delay is what makes the pitch bend as things move (Doppler).
/// </summary>
internal struct DelayChannel
{
    /// <summary>Gain below which it counts as silent.</summary>
    private const float Silent = 1e-5f;

    private double _delay;
    private Vector3 _gain;
    private BandSplit _bands;

    public float TargetDelay;
    public Vector3 TargetGain;

    public readonly bool Quiet => Loudest(_gain) < Silent && Loudest(TargetGain) < Silent;
    public readonly float Loudness => MathF.Max(_gain.Y, TargetGain.Y);

    private static float Loudest(Vector3 g) => MathF.Max(g.X, MathF.Max(g.Y, g.Z));

    /// <summary>Starts at the target instead of gliding there (<paramref name="fadeIn"/>: from silence).</summary>
    public void Snap(bool fadeIn)
    {
        _delay = TargetDelay;
        _gain = fadeIn ? Vector3.Zero : TargetGain;
        _bands.Clear();
    }

    /// <param name="ring">The voice's history, a power of two long.</param>
    /// <param name="start">Index of this block's first sample in it (already written).</param>
    /// <param name="follow">Share of the way to the targets covered in this block.</param>
    public void Render(float[] ring, int start, Span<float> output, float follow)
    {
        int count = output.Length, mask = ring.Length - 1;
        // At least one sample back, so interpolating never reads past what was written; at most what the ring still holds.
        double end = Math.Clamp(_delay + (TargetDelay - _delay) * follow, 1.0, ring.Length - count - 2);
        double delay = Math.Clamp(_delay, 1.0, ring.Length - count - 2), delayStep = (end - delay) / count;
        Vector3 goal = _gain + (TargetGain - _gain) * follow, gain = _gain, gainStep = (goal - _gain) / count;
        for (int i = 0; i < count; i++)
        {
            delay += delayStep;
            gain += gainStep;
            double at = i - delay;
            int whole = (int)Math.Floor(at);
            float part = (float)(at - whole);
            float a = ring[(start + whole) & mask], b = ring[(start + whole + 1) & mask];
            output[i] += _bands.Apply(a + (b - a) * part, gain);
        }
        _delay = end;
        _gain = goal;
        _bands.Settle();
    }
}

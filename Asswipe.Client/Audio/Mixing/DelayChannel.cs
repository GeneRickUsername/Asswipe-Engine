using System.Numerics;

namespace Asswipe.Client.Audio.Mixing;

/// <summary>
/// Reads a voice's recent past at a moving distance back, weighed per band, and adds it to an output. Delay and gain glide
/// to where they are sent; a gliding delay is what makes the pitch bend as things move (Doppler). The history is split
/// into bands once, when written, so every path of a voice shares that work.
/// </summary>
internal struct DelayChannel
{
    /// <summary>Gain below which it counts as silent.</summary>
    private const float Silent = 1e-5f;

    private double _delay;
    private Vector3 _gain;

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
    }

    /// <param name="ring">The voice's history in bands (<see cref="BandSplit.Split"/>), a power of two long.</param>
    /// <param name="start">Index of this block's first sample in it (already written).</param>
    /// <param name="follow">Share of the way to the targets covered in this block.</param>
    public void Render(Vector3[] ring, int start, Span<float> output, float follow)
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
            // Never negative (the delay is shorter than the ring), so truncating rounds down.
            double at = start + ring.Length + i - delay;
            int whole = (int)at;
            float part = (float)(at - whole);
            Vector3 a = ring[whole & mask], b = ring[(whole + 1) & mask];
            output[i] += Vector3.Dot(a + (b - a) * part, gain);
        }
        _delay = end;
        _gain = goal;
    }
}

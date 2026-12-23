using System.Numerics;

namespace Asswipe.Client.Audio.Mixing;

/// <summary>
/// Weighs the low, mid and high of a signal with two one-pole filters. The three parts always sum back to the input, and
/// no frequency comes out louder than the largest of the three gains, so it is safe inside a feedback loop.
/// </summary>
public struct BandSplit
{
    /// <summary>Hz where low meets mid, and mid meets high.</summary>
    public const float LowEdge = 400f, HighEdge = 4000f;

    public static readonly float LowStep = Step(LowEdge), HighStep = Step(HighEdge);

    private float _low, _mid;

    private static float Step(float hz) => 1f - MathF.Exp(-MathF.Tau * hz / AudioFormat.SampleRate);

    public float Apply(float x, float low, float mid, float high) => Vector3.Dot(Split(x), new Vector3(low, mid, high));

    /// <summary>The next sample as its [low, mid, high] parts. A dot product with the gains weighs them.</summary>
    public Vector3 Split(float x)
    {
        _low += LowStep * (x - _low);
        _mid += HighStep * (x - _mid);
        return new Vector3(_low, _mid - _low, x - _mid);
    }

    public float Apply(float x, Vector3 gain) => Apply(x, gain.X, gain.Y, gain.Z);

    /// <summary>Drops leftovers too small to hear, before they become denormals and slow everything down.</summary>
    public void Settle()
    {
        if (MathF.Abs(_low) < 1e-12f) _low = 0f;
        if (MathF.Abs(_mid) < 1e-12f) _mid = 0f;
    }

    public void Clear() => _low = _mid = 0f;
}

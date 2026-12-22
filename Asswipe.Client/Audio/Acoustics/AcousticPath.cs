using System.Numerics;

namespace Asswipe.Client.Audio.Acoustics;

public enum AcousticPathKind : byte
{
    /// <summary>Straight there, or through and around what is in the way.</summary>
    Direct,
    /// <summary>Mirrored off one or two surfaces: a distinct echo.</summary>
    Echo,
    /// <summary>Everything the first bounces scattered, summed into one arrival.</summary>
    Scattered,
}

/// <summary>One way a sound reaches the listener.</summary>
public struct AcousticPath
{
    /// <summary>Stays the same for the same way from solve to solve, so the mixer can glide it.</summary>
    public int Key;
    public AcousticPathKind Kind;
    /// <summary>Unit, from the listener toward where it is heard from.</summary>
    public Vector3 Direction;
    /// <summary>Metres travelled.</summary>
    public float Length;
    /// <summary>Amplitude [low, mid, high] against the source at its reference distance.</summary>
    public Vector3 Gain;
    /// <summary>The bounces, listener's side first (debug drawing); <see cref="Bounces"/> says how many are set.</summary>
    public Vector3 PointA, PointB;
    public int Bounces;
}

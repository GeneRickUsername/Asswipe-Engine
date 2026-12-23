using System.Numerics;

namespace Asswipe.Client.Audio.Mixing;

/// <summary>One arrival of a sound as the two ears get it: how late (samples), and how loud per band.</summary>
public struct EarTap
{
    public int Key;
    public float LeftDelay, RightDelay;
    public Vector3 Left, Right;
}

/// <summary>Everything the mixer needs to play one sound from where it is.</summary>
public sealed class EarMix
{
    public readonly List<EarTap> Taps = new();
    public Vector3 Reverb;
    /// <summary>Samples before the reverb starts.</summary>
    public float ReverbDelay;
}

using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Shared.Data.Body;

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

    /// <summary>Leaves what the listener's ears let through.</summary>
    public void Through(Senses ears)
    {
        if (ears == Senses.Whole) return;
        foreach (ref var tap in CollectionsMarshal.AsSpan(Taps)) (tap.Left, tap.Right) = (tap.Left * ears.Left, tap.Right * ears.Right);
        // It has no side, so one good ear is enough for it.
        Reverb *= ears.Best;
    }
}

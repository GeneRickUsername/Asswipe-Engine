namespace Asswipe.Client.Audio.Acoustics;

/// <summary>One ray's random numbers (SplitMix64), picked by which ray and lap it is and not by who traces it, or when.</summary>
public struct RayRandom
{
    private ulong _state;

    public RayRandom(int seed, int lap, int ray) =>
        _state = Mix(Mix((uint)seed) + (uint)lap) + (uint)ray * 0xD1342543DE82EF95UL;

    /// <summary>0 up to, not including, 1.</summary>
    public float NextSingle()
    {
        _state += 0x9E3779B97F4A7C15UL;
        return (Mix(_state) >> 40) * (1f / (1 << 24));
    }

    private static ulong Mix(ulong z)
    {
        z = (z ^ z >> 30) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ z >> 27) * 0x94D049BB133111EBUL;
        return z ^ z >> 31;
    }
}

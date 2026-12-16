namespace Asswipe.Shared.Combat;

/// <summary>
/// A random stream every machine can replay: each number is a hash of a seed and how many numbers were drawn before it,
/// so it holds no hidden state. The server picks a fighter's <see cref="Seed"/> and sends it to the clients (with the
/// fighter, or whenever it reseeds); every machine then draws the same numbers in the same order and picks the same
/// moves, with no per-pick packet. Single player seeds it locally.
/// </summary>
public struct SharedRandom
{
    /// <summary>The replicated seed (0: not seeded yet).</summary>
    public uint Seed;
    /// <summary>Numbers drawn so far (the next one's index). Sent with the seed when a late joiner needs to catch up.</summary>
    public uint Draws;

    public SharedRandom(uint seed, uint draws = 0) { Seed = seed; Draws = draws; }

    /// <summary>The number at <paramref name="index"/> of the stream of <paramref name="seed"/> (32 random bits).</summary>
    public static uint Hash(uint seed, uint index)
    {
        // SplitMix-style finalizer over the seed and the index: stateless, the same on every machine.
        ulong z = ((ulong)seed << 32 | index) + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return (uint)((z ^ (z >> 31)) >> 16);
    }

    /// <summary>The next 32 random bits.</summary>
    public uint NextUInt() => Hash(Seed, Draws++);

    /// <summary>The next whole number in [0, <paramref name="count"/>) (0 for a count under 2, which draws nothing).</summary>
    public int Range(int count) => count < 2 ? 0 : (int)((ulong)NextUInt() * (ulong)count >> 32);

    /// <summary>The next number in [0, 1).</summary>
    public float Value() => (NextUInt() >> 8) * (1f / 16777216f);
}

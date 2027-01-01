namespace Asswipe.Shared.Data.Ground;

/// <summary>
/// Stable 64-bit deterministic identifier for a procedurally scattered planetary foliage or rock instance.
/// Packed as: <c>[planetHash:16 | tier:1 | side:3 | cellX:15 | cellY:15 | slot:14]</c>.
/// Identical across client, server, and save files without storing untouched forests on disk.
/// </summary>
public readonly record struct FoliageId(ulong Value)
{
    public const int MaxSlotsPerCell = (1 << 14) - 1;

    public static FoliageId Create(int planetSeed, int tier, int side, int cellX, int cellY, int slot)
    {
        ulong pHash = Mix16((uint)planetSeed);
        ulong t = (ulong)(tier & 1);
        ulong s = (ulong)(side & 7);
        ulong cx = (ulong)(cellX & 0x7FFF);
        ulong cy = (ulong)(cellY & 0x7FFF);
        ulong sl = (ulong)(slot & 0x3FFF);
        ulong packed = (pHash << 48) | (t << 47) | (s << 44) | (cx << 29) | (cy << 14) | sl;
        return new FoliageId(packed);
    }

    public int Tier => (int)((Value >> 47) & 1UL);
    public int Side => (int)((Value >> 44) & 7UL);
    public int CellX => (int)((Value >> 29) & 0x7FFFUL);
    public int CellY => (int)((Value >> 14) & 0x7FFFUL);
    public int Slot => (int)(Value & 0x3FFFUL);

    public bool IsValid => Value != 0UL;

    private static ulong Mix16(uint x)
    {
        x ^= x >> 16;
        x *= 0x7FEB352Du;
        x ^= x >> 15;
        x *= 0x846CA68Bu;
        x ^= x >> 16;
        return x & 0xFFFFu;
    }

    public override string ToString() => $"Foliage#{Value:X16}";
}

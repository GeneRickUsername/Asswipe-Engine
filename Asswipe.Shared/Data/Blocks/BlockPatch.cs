using Asswipe.Shared.Prototypes.Blocks;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>
/// What blocks of one patch have in common: the block, and the air zone past each of the six sides (<see cref="AirMap.Outside"/>
/// for outside, <see cref="NoAir"/> where a block or nothing of its own is). <see cref="Covered"/> has a bit for each side
/// that another block lies flat against, so it feels that air's pressure but not its heat.
/// </summary>
public readonly record struct PatchKey(Block Block, byte Covered, int Down, int Up, int West, int East, int North, int South)
{
    public const int NoAir = -1;

    public int this[BlockSide side] => side switch
    {
        BlockSide.Down => Down, BlockSide.Up => Up,
        BlockSide.West => West, BlockSide.East => East,
        BlockSide.North => North, _ => South,
    };
}

/// <summary>
/// Matching blocks side by side, one thick and at most <see cref="AirMap.TileSize"/> m each way, with one temperature and
/// the same air on each side. Heat and pressure are worked out for all of them at once.
/// </summary>
public sealed class BlockPatch
{
    internal BlockPatch(int id, PatchKey key, BlockPrototype kind, bool seals, HashSet<BlockCell> cells, double temperature)
    {
        Id = id;
        Key = key;
        Kind = kind;
        Seals = seals;
        Cells = cells;
        Temperature = temperature;
        var sides = Enumerable.Range(0, BlockSides.Count).Select(s => (BlockSide)s).Where(s => key[s] != PatchKey.NoAir).ToList();
        Faces = sides.Where(s => (key.Covered & s.Bit()) == 0).GroupBy(s => key[s]).Select(g => (g.Key, g.Count() * cells.Count)).ToArray();
        PushedBy = seals ? sides.Select(s => key[s]).Distinct().ToArray() : [];
    }

    public int Id { get; }
    public PatchKey Key { get; }
    public BlockPrototype Kind { get; }
    /// <summary>Air can't pass it.</summary>
    public bool Seals { get; }
    public IReadOnlySet<BlockCell> Cells { get; }

    /// <summary>Degrees Celsius.</summary>
    public double Temperature { get; private set; }
    /// <summary>kJ that warm all of it by 1 degree.</summary>
    public double HeatCapacity => Math.Max(0.01, Kind.HeatCapacity) * Cells.Count;
    /// <summary>kJ in it, counted from 0 C.</summary>
    public double Heat => HeatCapacity * Temperature;

    /// <summary>m^2 toward each zone.</summary>
    internal (int Zone, int Area)[] Faces { get; }
    /// <summary>The zones whose air pushes on it.</summary>
    internal int[] PushedBy { get; }

    /// <summary>Adds heat, or takes it (kJ).</summary>
    public void Warm(double heat) => Temperature += heat / HeatCapacity;
}

/// <summary>Where heat passes between two patches that touch.</summary>
internal sealed class PatchLink
{
    public required BlockPatch A, B;
    /// <summary>Blocks of the one that touch a block of the other, counted per pair.</summary>
    public int Edges;
    /// <summary>They only differ in temperature: one patch again once that is close.</summary>
    public bool Alike;
}

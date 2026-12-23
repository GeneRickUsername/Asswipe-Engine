using Asswipe.Shared.Data.Blocks;

namespace Asswipe.Shared.Data.Spills;

/// <summary>The blocks of a grid: the sides that stop air stop liquid.</summary>
public sealed class GridGround(BlockGrid grid, BlockCatalog catalog, Func<AirMap?> air, Func<PatchMap?> heat, Func<double> outsidePressure) : ISpillGround
{
    public bool Open(BlockCell cell, BlockSide side) => catalog.Passage(grid, cell, side) is BlockPassage.Open or BlockPassage.Doorway;
    public float? Floor(BlockCell cell) => Open(cell, BlockSide.Down) ? null : 0f;
    public AirZone? ZoneAt(BlockCell cell) => air()?.ZoneAt(cell);
    public double OutsidePressure => outsidePressure();

    public double? Temperature(BlockCell cell, BlockSide side) => Block(cell, side)?.Temperature;
    public void Warm(BlockCell cell, BlockSide side, double heat) => Block(cell, side)?.Warm(heat);

    /// <summary>The block that makes up a side: a plate in the cell itself, or the next one over.</summary>
    private BlockPatch? Block(BlockCell cell, BlockSide side) =>
        heat() is not { } map ? null : (catalog.ShapeAt(grid, cell).Sealed & side.Bit()) != 0 ? map.At(cell) : map.At(cell.Next(side));
}

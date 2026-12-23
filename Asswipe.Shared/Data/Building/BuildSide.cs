namespace Asswipe.Shared.Data.Building;

/// <summary>What a step does to one side of a block that is covered side by side (a girder), or to one edge of a plate.</summary>
public enum BuildSide : byte
{
    /// <summary>It is about the whole block.</summary>
    None,
    /// <summary>Puts a sheet on.</summary>
    Cover,
    /// <summary>Welds the sheet that is there. With all six done it becomes the next block.</summary>
    Weld,
    /// <summary>
    /// Welds one edge of a plate (<see cref="Blocks.BlockSeams"/>), for every plate that meets there. With all four done a
    /// plate becomes the next block.
    /// </summary>
    Seam,
}

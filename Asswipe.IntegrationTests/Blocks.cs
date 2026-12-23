using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.YAML;

namespace Asswipe.IntegrationTests;

/// <summary>Small grids for the block tests, made of the shipped block types.</summary>
internal static class Blocks
{
    private static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Blocks"));
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Pipes"));
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Body"));
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Reactions"));
        return protos;
    });

    public static PrototypeManager Protos => Loaded.Value;
    public static RoomAirPrototype Air => Protos.Index<RoomAirPrototype>(RoomAirPrototype.DefaultId);
    private static readonly Lazy<SubstanceCatalog> Known = new(() => new SubstanceCatalog(Protos));
    public static SubstanceCatalog Substances => Known.Value;
    public static BlockRulesPrototype Rules => Protos.Index<BlockRulesPrototype>(BlockRulesPrototype.DefaultId);
    public static BlockCatalog Catalog() => new(id => Protos.TryIndex<BlockPrototype>(id));

    /// <summary>Floors of rows ('#' = structure), lowest first.</summary>
    public static BlockGrid Grid(params string[][] floors)
    {
        var grid = new BlockGrid();
        for (int y = 0; y < floors.Length; y++)
        for (int z = 0; z < floors[y].Length; z++)
        for (int x = 0; x < floors[y][z].Length; x++)
            if (floors[y][z][x] == '#') grid[new BlockCell(x, y, z)] = new Block(grid.TypeOf("Structure"), BlockSide.Down);
        return grid;
    }

    /// <summary>A sealed box with this much room inside; its inside starts at (1, 1, 1).</summary>
    public static string[][] Box(int width, int height, int depth)
    {
        string full = new('#', width + 2), hollow = "#" + new string('.', width) + "#";
        var lid = Enumerable.Repeat(full, depth + 2).ToArray();
        var ring = Enumerable.Repeat(hollow, depth).Prepend(full).Append(full).ToArray();
        return Enumerable.Repeat(ring, height).Prepend(lid).Append(lid).ToArray();
    }
}

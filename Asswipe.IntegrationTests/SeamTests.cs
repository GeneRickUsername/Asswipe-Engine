using System.Numerics;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Substances;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Seams between plates: who shares them, and how fast a room leaks through the open ones.</summary>
public sealed class SeamTests
{
    /// <summary>Whether a plate touches the edge a seam runs along, by geometry.</summary>
    [Fact]
    public void EveryPlateAtASeamHasThatEdge()
    {
        static HashSet<Vector3> Ends(BlockSeams.Edge edge)
        {
            Vector3 middle = edge.Cell.Center + (edge.Facing.Normal() + edge.Along.Normal()) * 0.5f;
            Vector3 along = Vector3.Abs(Vector3.Cross(edge.Facing.Normal(), edge.Along.Normal())) * 0.5f;
            return [middle - along, middle + along];
        }

        foreach (var facing in Enum.GetValues<BlockSide>())
        foreach (var along in Enum.GetValues<BlockSide>().Where(s => (BlockSeams.All(facing) & s.Bit()) != 0))
        {
            var around = BlockSeams.Around(new BlockCell(2, -3, 4), facing, along).ToList();
            Assert.Equal(8, around.Distinct().Count());
            Assert.All(around, edge => Assert.Equal(Ends(around[0]), Ends(edge)));
        }
    }

    [Theory]
    [InlineData(0, 150)] // a loose plate: two thirds gone in 2.5 minutes
    [InlineData(2, 300)] // half of it welded: twice as long
    public void ALoosePlateLeaksByItsOpenEdges(int welded, double seconds)
    {
        var (map, zone, outside) = Room(welded);
        Assert.False(map.Openings.Any(o => o.B == AirMap.Outside && !o.Doorway));
        double before = zone().Sum(z => z.Gas.Total);
        for (double t = 0; t < seconds; t += 0.1) AirFlow.Step(map, Blocks.Air, outside, 0.1);
        Assert.InRange(zone().Sum(z => z.Gas.Total) / before, 0.25, 0.42);
    }

    [Fact]
    public void AWeldedPlateHoldsTheAir()
    {
        var (map, zone, outside) = Room(4);
        double before = zone().Sum(z => z.Gas.Total);
        for (int i = 0; i < 1000; i++) AirFlow.Step(map, Blocks.Air, outside, 0.1);
        Assert.Equal(before, zone().Sum(z => z.Gas.Total), 6);
        Assert.DoesNotContain(map.Zones, z => z.Holed);
    }

    /// <summary>A sealed 5 x 4 x 3 m room in vacuum with one plate for a wall block, welded along some of its edges.</summary>
    private static (AirMap Map, Func<IEnumerable<AirZone>> Zones, GasMix Outside) Room(int welded)
    {
        var grid = Blocks.Grid(Blocks.Box(5, 3, 4));
        var cell = new BlockCell(0, 2, 2);
        grid[cell] = default;
        grid[cell] = new Block(grid.TypeOf(welded == BlockSeams.Edges ? "Plate" : "LoosePlate"), BlockSide.West);
        if (welded < BlockSeams.Edges)
            grid.SetDetail(cell, (ushort)Enum.GetValues<BlockSide>().Where(s => (BlockSeams.All(BlockSide.West) & s.Bit()) != 0).Take(welded).Sum(s => s.Bit()));
        double normal = Blocks.Air.StandardPressure;
        var map = new AirMap(grid, Blocks.Catalog(), volume => GasMix.Filling(Blocks.Substances, volume, Blocks.Air.Breathable, normal, normal));
        return (map, () => map.Zones, new GasMix(Blocks.Substances));
    }
}

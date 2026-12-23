using System.Numerics;
using Arch.Core;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Spills;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Powder: how it piles up, falls and sinks, and what of it can be stood on.</summary>
public sealed class PowderTests
{
    private static readonly Vector3 Middle = new(0.5f, 0f, 0.5f);
    private static readonly double Slope = Math.Tan(35 * Math.PI / 180);

    private static FluidPrototype? Kind(string id) => Blocks.Protos.TryIndex<FluidPrototype>(id);

    private static SpillMap Map(params string[][] floors) =>
        new(new GridGround(Blocks.Grid(floors), Blocks.Catalog(), () => null, () => null, () => 101.325), Blocks.Substances, new SpillRulesPrototype(), Kind);

    private static GasMix Of(string id, double litres)
    {
        var mix = new GasMix(Blocks.Substances);
        mix.Add(id, litres);
        return mix;
    }

    private static void Settle(SpillMap map)
    {
        int left = 5000;
        while (left-- > 0 && map.Step()) { }
        Assert.True(left > 0, "it never settles");
    }

    /// <summary>How high the powder stands over the floor (m).</summary>
    private static double Height(SpillMap map, int x, int z) =>
        Enumerable.Range(1, 6).Sum(y => map.At(new BlockCell(x, y, z)).Sum(map.Powder)) / 1000.0;

    [Fact]
    public void ThreeCubicMetresMakeAHeapOverFiveCells()
    {
        var map = Map(Blocks.Box(9, 5, 9));
        map.Drop(new BlockCell(5, 1, 5), Middle, Of("IronOre", 3000));
        Settle(map);
        Assert.Equal(3000.0, map.Total, 1e-6);
        Assert.Equal(5, map.Patches.Select(p => (p.Cell.X, p.Cell.Z)).Distinct().Count());
        Assert.InRange(Height(map, 5, 5), 1.1, 1.2);
        Assert.InRange(Height(map, 4, 5), 0.43, 0.5);
    }

    [Fact]
    public void ABigHeapIsNowhereTooSteepAndLosesNothing()
    {
        var map = Map(Blocks.Box(9, 5, 9));
        for (int i = 0; i < 15; i++) { map.Drop(new BlockCell(5, 5, 5), Middle, Of("Sand", 1000)); for (int s = 0; s < 5; s++) map.Step(); }
        Settle(map);
        Assert.Equal((15000.0, 0.0), (Math.Round(map.Total, 5), map.Lost));
        for (int x = 1; x < 9; x++)
        for (int z = 1; z <= 9; z++)
            Assert.True(Math.Abs(Height(map, x, z) - Height(map, x + 1, z)) <= Slope + 0.01, $"too steep at {x}, {z}: {Height(map, x, z):0.00} and {Height(map, x + 1, z):0.00}");
        // Nothing hangs over a gap.
        Assert.All(map.Patches.Where(p => p.Afloat), p => Assert.True(map.At(p.Cell.Next(BlockSide.Down)).Sum(q => q.Holds.Total) > 999.0));
    }

    [Fact]
    public void DustStaysOnALedgeAndAHeapGoesOver()
    {
        string full = "######", ring = "#....#", ledge = "###..#";
        var map = Map([full, full, full], [full, ring, full], [full, ledge, full], [full, ring, full], [full, full, full]);
        map.Drop(new BlockCell(2, 3, 1), Middle, Of("Dust", 100));
        Settle(map);
        Assert.All(map.Patches, p => Assert.Equal(3, p.Cell.Y));
        map.Drop(new BlockCell(2, 3, 1), Middle, Of("Dust", 1000));
        Settle(map);
        Assert.Equal(1100.0, map.Total, 1e-6);
        Assert.InRange(map.At(new BlockCell(2, 3, 1)).Sum(map.Powder), 300.0, 351.0); // it ends half a cell from the middle
        Assert.Contains(map.Patches, p => p.Cell.Y == 1);
    }

    [Fact]
    public void ItFallsOffWallsUnlessItSticks()
    {
        var map = Map(Blocks.Box(3, 3, 3));
        var wall = new BlockCell(1, 3, 2);
        map.Add(wall, new Vector3(0f, 0.5f, 0.5f), Vector3.UnitX, Of("Dust", 1));
        map.Add(new BlockCell(3, 3, 2), new Vector3(1f, 0.5f, 0.5f), -Vector3.UnitX, Of("DriedBlood", 0.1));
        Settle(map);
        Assert.Empty(map.At(wall));
        Assert.Equal(1.0, map.At(new BlockCell(1, 1, 2)).Sum(map.Powder), 1e-6);
        Assert.Equal(0.1, map.At(new BlockCell(3, 3, 2)).Sum(map.Powder), 1e-6);
    }

    [Fact]
    public void ItSinksThroughWater()
    {
        var map = Map(Blocks.Box(1, 3, 1));
        map.Drop(new BlockCell(1, 1, 1), Middle, Of("Water", 1200));
        Settle(map);
        map.Drop(new BlockCell(1, 3, 1), Middle, Of("Sand", 500));
        Settle(map);
        Assert.Equal(1700.0, map.Total, 1e-6);
        Assert.Equal(500.0, map.At(new BlockCell(1, 1, 1)).Sum(map.Powder), 0.2);
        Assert.Equal(700.0, map.At(new BlockCell(1, 2, 1)).Sum(map.Liquid), 0.2);
    }

    [Fact]
    public void WhatIsDugOutFromBelowFallsIn()
    {
        var map = Map(Blocks.Box(1, 3, 1));
        for (int i = 0; i < 2; i++) map.Drop(new BlockCell(1, 1, 1), Middle, Of("Sand", 1000));
        Settle(map);
        var low = Assert.Single(map.At(new BlockCell(1, 1, 1)));
        map.TakePowder(low, 600);
        map.Touch(low);
        Settle(map);
        Assert.Equal((1000.0, 400.0), (Math.Round(low.Holds.Total, 3), Math.Round(map.At(new BlockCell(1, 2, 1)).Sum(p => p.Holds.Total), 3)));
    }

    [Fact]
    public void AHeapIsSolidInStepsAndRisesOneAtATime()
    {
        var solids = new PileSolids();
        BlockCell low = new(0, 0, 0), high = new(0, 1, 0), dust = new(1, 0, 0);
        void Step()
        {
            solids.Want(low, 0f, 1000, 0.1f);
            solids.Want(high, 0f, 260, 0.1f);
            solids.Want(dust, 0f, 60, 0.1f);
            solids.Step(0.1f);
        }
        Step();
        Assert.Equal(0.1f, solids.Piles[low].Top, 1e-4f);
        for (int i = 0; i < 20; i++) Step();
        Assert.Equal(2, solids.Piles.Count);
        Assert.Equal((1f, 0.2f), (solids.Piles[low].Top, MathF.Round(solids.Piles[high].Top, 3)));
        int settled = solids.Revision;
        Step();
        Assert.Equal(settled, solids.Revision);
        solids.Step(0.1f); // nothing wanted: all gone at once
        Assert.Empty(solids.Piles);
    }

    [Fact]
    public void RaysMeetHeapsUnlessTheyLookForTheFloor()
    {
        using var world = World.Create();
        var piles = new PileMap();
        piles.Of(Entity.Null).Want(new BlockCell(0, 0, 0), 0f, 500, 0.5f);
        piles.Of(Entity.Null).Step(0.5f);
        IWorldQuery query = new MapCollisionQuery(world, Blocks.Catalog(), piles);
        Assert.True(query.RaycastWorld(new Vector3(0.5f, 2f, 0.5f), -Vector3.UnitY, 5f, out var hit));
        Assert.Equal((1.5f, Vector3.UnitY), (hit.Distance, hit.Normal));
        Assert.False(query.RaycastUnderPiles(new Vector3(0.5f, 2f, 0.5f), -Vector3.UnitY, 5f, out _));
        Assert.False(query.RaycastWorld(new Vector3(1.5f, 2f, 0.5f), -Vector3.UnitY, 5f, out _));
    }
}

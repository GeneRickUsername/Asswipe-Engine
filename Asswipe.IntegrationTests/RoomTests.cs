using Asswipe.Shared.Data.Blocks;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Rooms from blocks: what is sealed, what becomes of the gas when blocks change, and how air leaves.</summary>
public sealed class RoomTests
{
    /// <summary>A grid with its rooms, changed the way the game changes it.</summary>
    private sealed class Ship
    {
        public readonly BlockGrid Grid;
        public readonly BlockCatalog Catalog = Blocks.Catalog();
        public readonly AirMap Map;
        public double OutsidePressure;

        public Ship(string[][] floors, Action<BlockGrid>? also = null)
        {
            Grid = Blocks.Grid(floors);
            also?.Invoke(Grid);
            Map = new AirMap(Grid, Catalog, v => Air(v, 101.325));
        }

        public static GasMix Air(double volume, double pressure) => GasMix.Filling(Blocks.Substances, volume, Blocks.Air.Breathable, pressure, Blocks.Air.StandardPressure);
        private GasMix Outside(double volume) => Air(volume, OutsidePressure);

        public void Set(int x, int y, int z, string? block, BlockSide facing = BlockSide.Down, bool open = false)
        {
            var cell = new BlockCell(x, y, z);
            var before = Grid[cell];
            Grid[cell] = block == null ? Block.Empty : new Block(Grid.TypeOf(block), facing, open);
            Map.Changed(cell, before, Outside);
        }

        public void Run(double seconds)
        {
            int steps = (int)Math.Round(seconds / Blocks.Air.StepSeconds);
            for (int i = 0; i < steps; i++) AirFlow.Step(Map, Blocks.Air, Outside(1), Blocks.Air.StepSeconds, i % 2 == 1);
        }

        public Room Only => Assert.Single(Map.Rooms);
        public double Total => Map.Zones.Sum(z => z.Gas.Total);
        public double Litres(string gas) => Map.Zones.Sum(z => z.Gas[gas]);
        public double Pressure(Room room) => room.Pressure(Blocks.Air.StandardPressure);
    }

    [Fact]
    public void ARoomIsItsCellsAtNormalPressure()
    {
        var room = new Ship(Blocks.Box(5, 3, 4)).Only;
        Assert.Equal(60, room.Volume);
        Assert.Equal(60_000, room.Litres, 1);
        Assert.All(room.Zones, z => Assert.Equal(21.3, z.Pressure("Oxygen", 101.325), 1));
    }

    [Fact]
    public void CellsMergeIntoZonesOfAtMostFiveMetres()
    {
        var ship = new Ship(Blocks.Box(13, 7, 6));
        Assert.Equal(13 * 7 * 6, ship.Only.Volume);
        Assert.Equal(3 * 2 * 2, ship.Map.Zones.Count); // x 1-13, y 1-7, z 1-6 over tiles of 5
        Assert.All(ship.Map.Zones, z => Assert.True(z.Volume <= 125));
        // A wall inside a tile makes two zones of it, and only of it.
        int before = ship.Map.Zones.Count;
        for (int y = 1; y <= 7; y++) for (int z = 1; z <= 6; z++) ship.Set(3, y, z, "Plate", BlockSide.West);
        Assert.Equal((2, before + 4), (ship.Map.Rooms.Count, ship.Map.Zones.Count));
    }

    [Fact]
    public void GasTakesTimeToCrossABigRoom()
    {
        var ship = new Ship(Blocks.Box(28, 3, 4));
        double before = ship.Total;
        AirZone near = ship.Map.ZoneAt(new(1, 1, 1))!, far = ship.Map.ZoneAt(new(28, 1, 1))!;
        near.Gas.Add("CarbonDioxide", near.Gas.Take(0.2).Total);
        double Share(AirZone z) => z.Gas["CarbonDioxide"] / z.Volume;
        ship.Run(5);
        Assert.True(Share(far) < 0.05 * Share(near), $"far {Share(far):0.00}, near {Share(near):0.00} after 5 s");
        ship.Run(1800);
        Assert.Equal(1.0, Share(far) / Share(near), 0.05); // as close as neighbours count as equal
        Assert.Equal(before, ship.Total, 3);

        // Then it rests: no zone changes any more.
        var versions = ship.Map.Zones.Select(z => z.Gas.Version).ToList();
        ship.Run(10);
        Assert.Equal(versions, ship.Map.Zones.Select(z => z.Gas.Version));
    }

    [Fact]
    public void PressureFallsFirstNearTheHole()
    {
        var ship = new Ship(Blocks.Box(28, 3, 4));
        ship.Set(0, 2, 2, null);
        AirZone near = ship.Map.ZoneAt(new(1, 1, 1))!, far = ship.Map.ZoneAt(new(28, 1, 1))!;
        ship.Run(0.5);
        Assert.True(near.Pressure(101.325) < far.Pressure(101.325) - 0.5, $"{near.Pressure(101.325):0.0} and {far.Pressure(101.325):0.0} kPa");
        for (int i = 0; i < 1500; i++)
        {
            ship.Run(0.1);
            Assert.All(ship.Map.Zones, z => Assert.All(z.Gas.Litres.Values, l => Assert.True(l >= 0)));
        }
        Assert.Empty(ship.Map.Zones);
    }

    [Fact]
    public void AirDoesNotPassCorners()
    {
        // The two hollows touch along an edge.
        var ship = new Ship([["####", "####", "####", "####"], ["####", "#.##", "##.#", "####"], ["####", "####", "####", "####"]]);
        Assert.Equal([1, 1], ship.Map.Rooms.Select(r => r.Volume));
        // Neither does a missing edge block let it out.
        var box = new Ship(Blocks.Box(3, 3, 3));
        box.Set(0, 0, 2, null);
        Assert.False(box.Only.Holed);
        Assert.Empty(box.Map.Openings);
    }

    [Fact]
    public void AWallOfPlatesSplitsTheGasByVolumeAndTakingItDownAddsItUp()
    {
        var ship = new Ship(Blocks.Box(6, 2, 2));
        foreach (var zone in ship.Only.Zones) zone.Gas.Add("CarbonDioxide", 25 * zone.Volume);
        double before = ship.Total;
        // Four plates against the west side of x = 3: 2 of 6 metres on one side.
        foreach (var (y, z) in new[] { (1, 1), (1, 2), (2, 1), (2, 2) }) ship.Set(3, y, z, "Plate", BlockSide.West);
        Assert.Equal([8, 16], ship.Map.Rooms.Select(r => r.Volume).Order());
        Assert.Equal(before, ship.Total, 3);
        Assert.Equal([200.0, 400.0], ship.Map.Rooms.Select(r => Math.Round(r.Zones.Sum(z => z.Gas["CarbonDioxide"]), 3)).Order());

        ship.Set(3, 1, 1, null);
        Assert.Equal(24, ship.Only.Volume);
        Assert.Equal(before, ship.Total, 0.001);
    }

    [Fact]
    public void ASolidBlockSqueezesTheAirAndGivesTheSpaceBack()
    {
        var ship = new Ship(Blocks.Box(2, 1, 1));
        double before = ship.Total;
        ship.Set(1, 1, 1, "Structure");
        Assert.Equal((1, 202.65), (ship.Only.Volume, Math.Round(ship.Pressure(ship.Only), 2)));
        ship.Set(1, 1, 1, null);
        Assert.Equal(2, ship.Only.Volume);
        Assert.Equal(before, ship.Total, 0.001);
    }

    [Fact]
    public void AMissingBlockDrainsTheRoomInSeconds()
    {
        var ship = new Ship(Blocks.Box(5, 3, 4));
        ship.Set(0, 2, 2, null);
        Assert.True(ship.Only.Holed);
        Assert.Equal(61, ship.Only.Volume); // the gap in the wall counts as inside
        Assert.Equal(1, Assert.Single(ship.Map.Openings, o => o.B == AirMap.Outside).Area);
        ship.Run(3);
        Assert.InRange(ship.Only.Litres / 60_000, 0.3, 0.42); // the design doc: two thirds gone in 3 s

        // Plugged in time, it keeps what is left.
        double left = ship.Total;
        ship.Set(0, 2, 2, "Structure");
        ship.Run(5);
        Assert.False(ship.Only.Holed);
        Assert.Equal(left, ship.Total, 3);

        // Left alone it becomes part of outside, and closing it then shuts in vacuum.
        ship.Set(0, 2, 2, null);
        ship.Run(30);
        Assert.Empty(ship.Map.Rooms);
        ship.Set(0, 2, 2, "Structure");
        Assert.Equal((60, 0.0), (ship.Only.Volume, ship.Only.Litres));
    }

    [Fact]
    public void ADoorJoinsTwoRoomsWithoutMakingThemOne()
    {
        var ship = new Ship(Blocks.Box(6, 1, 1), g => g[new BlockCell(3, 1, 1)] = new Block(g.TypeOf("Door"), BlockSide.West));
        Assert.Equal([2, 4], ship.Map.Rooms.Select(r => r.Volume).Order());
        Assert.DoesNotContain(ship.Map.Openings, o => o.Doorway);

        var small = ship.Map.ZoneAt(new BlockCell(1, 1, 1))!;
        small.Gas.Take(1);
        double before = ship.Total;
        ship.Set(3, 1, 1, "Door", BlockSide.West, open: true);
        Assert.Equal(1, Assert.Single(ship.Map.Openings, o => o.Doorway).Area);
        ship.Run(20);
        Assert.Equal(2, ship.Map.Rooms.Count);
        Assert.Equal(before, ship.Total, 3);
        Assert.All(ship.Map.Rooms, r => Assert.Equal(ship.Pressure(ship.Map.Rooms.First()), ship.Pressure(r), 0.05));
    }

    [Fact]
    public void AnOpenDoorSlowlyMixesTwoRoomsAtEqualPressure()
    {
        var ship = new Ship(Blocks.Box(9, 3, 3), g =>
        {
            for (int y = 1; y <= 3; y++)
            for (int z = 1; z <= 3; z++) g[new BlockCell(5, y, z)] = new Block(g.TypeOf(y == 1 && z == 2 ? "Door" : "Structure"), BlockSide.West, y == 1 && z == 2);
        });
        AirZone here = ship.Map.ZoneAt(new BlockCell(1, 1, 1))!, there = ship.Map.ZoneAt(new BlockCell(8, 1, 1))!;
        here.Gas.Add("CarbonDioxide", here.Gas.Take(0.5).Total);
        double before = ship.Total, carbon = ship.Litres("CarbonDioxide");
        ship.Run(5);
        Assert.InRange(there.Gas["CarbonDioxide"] / there.Volume / (carbon / ship.Map.Zones.Sum(z => z.Volume)), 0.02, 0.5);
        ship.Run(900);
        Assert.Equal(carbon / ship.Map.Zones.Sum(z => z.Volume), there.Gas["CarbonDioxide"] / there.Volume, 0.5);
        Assert.Equal(before, ship.Total, 0.001);
        Assert.Equal(carbon, ship.Litres("CarbonDioxide"), 0.001);
    }

    [Fact]
    public void ABlockGoneBetweenTwoRoomsAddsThemTogether()
    {
        var ship = new Ship([["#####", "#####", "#####"], ["#####", "#.#.#", "#####"], ["#####", "#####", "#####"]]);
        ship.Map.ZoneAt(new BlockCell(1, 1, 1))!.Gas.Take(1);
        ship.Set(2, 1, 1, null);
        Assert.Equal(3, ship.Only.Volume);
        Assert.Equal(1000, ship.Total, 0.001);
    }

    [Fact]
    public void ClosingARoomOnAPlanetShutsInThatAir()
    {
        var ship = new Ship(Blocks.Box(2, 2, 2)) { OutsidePressure = 50 };
        ship.Set(0, 1, 1, null);
        ship.Run(60);
        Assert.Empty(ship.Map.Rooms);
        ship.Set(0, 1, 1, "Structure");
        Assert.Equal(8, ship.Only.Volume);
        Assert.Equal(50.0, ship.Pressure(ship.Only), 0.6);
    }

    /// <summary>After any run of changes, the sealed zones are the ones a fresh look finds, and no gas appeared.</summary>
    [Fact]
    public void ChangingBlocksOneByOneEndsWhereAFreshLookDoes()
    {
        int compared = 0;
        for (int seed = 0; seed < 30; seed++)
        {
            var random = new Random(seed);
            var ship = new Ship(Blocks.Box(7, 4, 6));
            for (int i = 0; i < 120; i++)
            {
                double before = ship.Total;
                string? block = random.Next(6) switch { 0 or 1 => "Structure", 2 or 3 => "Plate", 4 => "Door", _ => null };
                ship.Set(random.Next(0, 9), random.Next(0, 6), random.Next(0, 8), block, (BlockSide)random.Next(6), random.Next(2) == 0);
                Assert.True(ship.Total <= before + 1e-6, $"seed {seed} change {i}: gas from nowhere");

                var fresh = new AirMap(ship.Grid, ship.Catalog, v => new GasMix(Blocks.Substances));
                foreach (var zone in fresh.Zones)
                {
                    int id = ship.Map.ZoneIdAt(zone.Cells.First());
                    Assert.True(id != AirMap.Outside && ship.Map.Find(id)!.Cells.SetEquals(zone.Cells), $"seed {seed} change {i}: a sealed zone of {zone.Volume} m3 differs");
                    compared++;
                }
                // Anything more is air that still has a way out through a hole.
                Assert.All(ship.Map.Rooms.Where(r => !r.Holed), r => Assert.True(fresh.ZoneIdAt(r.Zones[0].Cells.First()) != AirMap.Outside, $"seed {seed} change {i}: an open room thinks it is sealed"));
                var openings = ship.Map.Openings;
                Assert.Equal(openings.Count, openings.Select(o => (Math.Min(o.A, o.B), Math.Max(o.A, o.B))).Distinct().Count());
            }
        }
        Assert.True(compared > 500, $"{compared} zones compared");
    }
}

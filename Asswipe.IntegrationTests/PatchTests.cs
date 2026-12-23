using Arch.Core;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Pipes;
using Asswipe.Shared.Network;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Pipes;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Blocks in patches: which share one, how heat passes through them, and what pressure does to them and to pipes.</summary>
public sealed class PatchTests
{
    private const double Normal = 101.325;

    private sealed class Ship
    {
        public readonly BlockGrid Grid;
        public readonly BlockCatalog Catalog = Blocks.Catalog();
        public readonly AirMap Air;
        public readonly PatchMap Map;
        public Surroundings Outside = new(new GasMix(Blocks.Substances), -270);

        public Ship(BlockGrid grid)
        {
            Grid = grid;
            Air = new AirMap(grid, Catalog, v => Fill(v, Normal));
            Map = new PatchMap(grid, Catalog, Air, 15, Blocks.Rules.SharesHeatWithin);
        }

        public static GasMix Fill(double volume, double pressure) => GasMix.Filling(Blocks.Substances, volume, Blocks.Air.Breathable, pressure, Normal);

        public void Set(BlockCell cell, string? block, BlockSide facing = BlockSide.Down)
        {
            var before = Grid[cell];
            Grid[cell] = block == null ? Block.Empty : new Block(Grid.TypeOf(block), facing);
            Air.Changed(cell, before, v => Fill(v, 0));
            Map.Refresh();
        }

        public void Warm(double seconds, double step = 1)
        {
            for (double t = 0; t < seconds; t += step) PatchHeat.Step(Map, Air, Blocks.Air, Blocks.Rules, Outside, step);
        }

        /// <summary>Runs pressure and nothing else. Blocks that break are gone, but the air stays.</summary>
        public List<BlockCell> Press(double seconds)
        {
            var broken = new List<BlockCell>();
            for (int i = 0; i < (int)Math.Round(seconds * 10); i++)
                BlockStress.Step(Map, Grid, Air, Blocks.Air, Blocks.Rules, Outside, 0.1, (cell, whole) =>
                {
                    if (whole <= 0 && Grid.IntegrityAt(cell) > 0) broken.Add(cell);
                    Grid.SetIntegrity(cell, (float)whole, false);
                });
            return broken;
        }

        public void Pressure(double kPa)
        {
            foreach (var zone in Air.Zones) { zone.Gas.Take(1); zone.Gas.Add(Fill(zone.Volume, kPa)); }
        }

        public double Heat => Map.Patches.Sum(p => p.Heat) + Air.Zones.Sum(z => z.Gas.Heat);
    }

    /// <summary>A sealed room of single blocks set against its six sides, with nothing at its edges and corners.</summary>
    private static BlockGrid Shell(int width, int height, int depth, string block)
    {
        var grid = new BlockGrid();
        int type = grid.TypeOf(block);
        for (int x = 0; x <= width + 1; x++)
        for (int y = 0; y <= height + 1; y++)
        for (int z = 0; z <= depth + 1; z++)
        {
            var ends = new[] { (x, width, BlockSide.East, BlockSide.West), (y, height, BlockSide.Up, BlockSide.Down), (z, depth, BlockSide.South, BlockSide.North) };
            if (ends.Count(e => e.Item1 == 0 || e.Item1 == e.Item2 + 1) != 1) continue;
            var end = ends.First(e => e.Item1 == 0 || e.Item1 == e.Item2 + 1);
            grid[new(x, y, z)] = new Block(type, end.Item1 == 0 ? end.Item3 : end.Item4);
        }
        return grid;
    }

    [Fact]
    public void AWallIsPatchesOfAtMostFiveByFive()
    {
        var ship = new Ship(Shell(12, 4, 4, "Plate"));
        Assert.Equal(ship.Grid.BlockCount, ship.Map.Patches.Sum(p => p.Cells.Count));
        Assert.All(ship.Map.Patches, p =>
        {
            Assert.Single(p.Cells.Select(c => ship.Grid[c]).Distinct());
            Assert.Equal(1, Math.Min(Math.Min(Span(p, c => c.X), Span(p, c => c.Y)), Span(p, c => c.Z)));
            Assert.True(p.Cells.Count <= 25);
        });
        Assert.True(ship.Map.Patches.Count <= 20, $"{ship.Map.Patches.Count} patches for {ship.Grid.BlockCount} blocks");

        static int Span(BlockPatch p, Func<BlockCell, int> axis) => p.Cells.Max(axis) - p.Cells.Min(axis) + 1;
    }

    [Fact]
    public void ChangesFindOnlyWhatIsNearAgainAndKeepTheHeat()
    {
        var ship = new Ship(Blocks.Grid(Blocks.Box(14, 3, 4)));
        foreach (var patch in ship.Map.Patches) patch.Warm(patch.HeatCapacity * (patch.Id % 7)); // all different
        double heat = ship.Map.Patches.Sum(p => p.Heat);
        var far = ship.Map.At(new(15, 2, 2))!;
        var at = new BlockCell(0, 2, 2);
        double gone = ship.Map.At(at)!.Temperature * 100;

        ship.Set(at, null);
        Assert.Null(ship.Map.At(at));
        Assert.Same(far, ship.Map.At(new(15, 2, 2)));
        Assert.Equal(heat - gone, ship.Map.Patches.Sum(p => p.Heat), 1e-6);
        ship.Set(at, "Structure");
        Assert.Equal(heat - gone + 1500, ship.Map.Patches.Sum(p => p.Heat), 1e-6);
        Assert.Equal(ship.Grid.BlockCount, ship.Map.Patches.Sum(p => p.Cells.Count));
    }

    [Fact]
    public void ABlockWithAnotherTemperatureJoinsThePatchOnceItIsClose()
    {
        var ship = new Ship(Blocks.Grid(Blocks.Box(4, 3, 3)));
        ship.Outside = new(ship.Outside.Air, 60);
        foreach (var patch in ship.Map.Patches) patch.Warm(patch.HeatCapacity * 45);
        foreach (var zone in ship.Air.Zones) zone.Gas.Temperature = 60;
        var at = new BlockCell(0, 2, 2);
        ship.Set(at, null);
        ship.Set(at, "Structure");
        Assert.Single(ship.Map.At(at)!.Cells);
        ship.Warm(100 * 3600, 60);
        Assert.True(ship.Map.At(at)!.Cells.Count > 1);
    }

    [Fact]
    public void HeatOnlyMovesBetweenBlocksAndAir()
    {
        var ship = new Ship(Blocks.Grid(Blocks.Box(6, 3, 4)));
        ship.Outside = new(ship.Outside.Air, 15);
        ship.Map.At(new(3, 0, 2))!.Warm(5000);
        // Nothing outside is as warm as the hull, so only look at the inside until it reaches it.
        foreach (var patch in ship.Map.Patches.Where(p => p != ship.Map.At(new(3, 0, 2)))) Assert.Equal(15, patch.Temperature, 1e-9);
        double air = ship.Air.Zones.Sum(z => z.Gas.Heat);
        ship.Warm(60);
        Assert.True(ship.Air.Zones.Sum(z => z.Gas.Heat) > air);
        Assert.True(ship.Map.At(new(3, 0, 2))!.Temperature < 65);
        Assert.Contains(ship.Map.Patches, p => p != ship.Map.At(new(3, 0, 2)) && p.Temperature > 15);
    }

    [Theory]
    [InlineData("Plate", 0.2, 0.35)] // about 15 minutes
    [InlineData("InsulatedPlate", 2, 4)]
    public void ASteelRoomInSpaceCoolsAtItsRealSpeed(string block, double least, double most)
    {
        var ship = new Ship(Shell(5, 3, 4, block));
        Assert.Equal(60, ship.Air.Zones.Sum(z => z.Volume));
        foreach (var patch in ship.Map.Patches) patch.Warm(patch.HeatCapacity * 5);
        foreach (var zone in ship.Air.Zones) zone.Gas.Temperature = 20;
        double hours = 0;
        for (; ship.Air.Zones.Average(z => z.Gas.Temperature) > 0 && hours < 24; hours += 1 / 3600.0) ship.Warm(1);
        Assert.InRange(hours, least, most);
    }

    [Fact]
    public void AWindowGivesWayBeforeAPlateDoes()
    {
        var grid = Shell(4, 3, 3, "Plate");
        var pane = new BlockCell(0, 2, 2);
        grid[pane] = new Block(grid.TypeOf("Window"), BlockSide.East);
        var ship = new Ship(grid);
        Assert.Empty(ship.Press(60)); // normal air against vacuum
        ship.Pressure(190);
        Assert.Equal([pane], ship.Press(120));
    }

    [Fact]
    public void PressureWearsABlockDownFasterAndFaster()
    {
        var rules = Blocks.Rules;
        Assert.Equal(1.0, BlockStress.After(1, 300, 300, 1, rules));
        Assert.Equal(0.8, BlockStress.After(1, 600, 300, 1, rules), 1e-6);
        Assert.Equal(0.0, BlockStress.After(1, 900, 300, 0.1, rules));
        Assert.True(0.5 - BlockStress.After(0.5, 330, 300, 1, rules) > 1.0 - BlockStress.After(1, 330, 300, 1, rules));
        var plate = Blocks.Protos.Index<BlockPrototype>("Plate");
        Assert.Equal((300.0, 150.0), (BlockStress.Holds(plate, 15), Math.Round(BlockStress.Holds(plate, 600), 6)));
    }

    [Fact]
    public void AWallDoesNotGiveWayAllAtOnce()
    {
        var ship = new Ship(Shell(4, 3, 3, "Window"));
        ship.Pressure(180);
        int broken = 0;
        for (int i = 0; i < 600 && broken == 0; i++) broken = ship.Press(0.1).Count;
        Assert.InRange(broken, 1, ship.Grid.BlockCount / 4);
    }

    [Fact]
    public void DamageSurvivesTheWireAndTheBlockTakesItAlong()
    {
        var world = World.Create();
        var grid = Blocks.Grid(Blocks.Box(3, 3, 3));
        var at = new BlockCell(0, 2, 2);
        grid.SetIntegrity(at, 0.4f, true);
        var writer = new NetDataWriter();
        EntityComponentHelper.SerializeComponentDynamic(world.Create(new BlockGridComponent { Grid = grid }), typeof(BlockGridComponent), writer);
        var read = ((BlockGridComponent)EntityComponentHelper.ReadComponentBoxed(typeof(BlockGridComponent), new NetDataReader(writer.CopyData()))).Grid;
        World.Destroy(world);
        Assert.Equal((0.4f, 1.0), ((float)read.IntegrityAt(at), read.IntegrityAt(new(0, 1, 2))));
        grid[at] = Block.Empty;
        grid[at] = new Block(grid.TypeOf("Structure"), BlockSide.Down);
        Assert.Equal(1.0, grid.IntegrityAt(at));

        var sent = new BlockDamagedMessage { GridNetId = 9, X = -4, Y = 2, Z = 70000, Integrity = 0.3f };
        writer.Reset();
        sent.Serialize(writer);
        var got = new BlockDamagedMessage();
        got.Deserialize(new NetDataReader(writer.CopyData()));
        Assert.Equal(sent, got);
    }

    private static PipePartPrototype? Part(string id) => Blocks.Protos.TryIndex<PipePartPrototype>(id);

    [Fact]
    public void APipeInAWallWarmsTheWallAsMuchAsItCools()
    {
        var ship = new Ship(Blocks.Grid(Blocks.Box(4, 3, 3)));
        var pipes = new PipeGrid();
        var map = new PipeMap(pipes, Part, Blocks.Substances);
        map.Changed(pipes.Place(new(5, 2, 2), Part("LiquidPipe")!, BlockSide.East, Part), null);
        var net = map.Nets[0];
        net.Add("Water", 20);
        net.Temperature = 60;
        net.Settle(Normal);
        double heat = net.Heat + ship.Map.Patches.Sum(p => p.Heat);
        for (int i = 0; i < 3600; i++) PipeHeat.Step(map, ship.Grid, ship.Catalog, ship.Air, ship.Map, Blocks.Air, Blocks.Rules, ship.Outside, 1);
        Assert.InRange(net.Temperature, 40, 58);
        Assert.Equal(heat, net.Heat + ship.Map.Patches.Sum(p => p.Heat), 1e-6);
    }

    [Theory]
    [InlineData(29.5, true)] // brim-full: the ice has no room
    [InlineData(25, false)]
    public void AFullPipeBurstsWhenItFreezes(double water, bool bursts)
    {
        var ship = new Ship(Blocks.Grid(Blocks.Box(4, 3, 3)));
        var pipes = new PipeGrid();
        var map = new PipeMap(pipes, Part, Blocks.Substances);
        map.Changed(pipes.Place(new(2, 2, 2), Part("LiquidPipe")!, BlockSide.East, Part), null);
        map.Nets[0].Add("Water", water);
        map.Nets[0].Temperature = 5;
        var burst = new List<PipePart>();
        void Step() => PipeStress.Step(map, ship.Air, Blocks.Air, Blocks.Rules, ship.Outside, 0.1, burst.Add);
        Step();
        Assert.Empty(burst);
        map.Nets[0].Warm(-water * (5 * 4.19 + 334 + 10));
        map.Nets[0].Settle(Normal);
        Assert.True(map.Nets[0]["Ice"] > water);
        Step();
        Assert.Equal(bursts, burst.Count > 0);
    }
}

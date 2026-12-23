using Arch.Core;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Pipes;
using Asswipe.Shared.Components.Pipes;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Pipes;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Pipe nets: what is joined, what becomes of the contents when pipes change, and what devices, vents and broken ends move.</summary>
public sealed class PipeTests
{
    private const double Normal = 101.325;

    /// <summary>Two sealed rooms in a row, x 1-5 and 7-11 (y 1-3, z 1-3), with a solid wall at x 6. Pipes run along x at y 2, z 2.</summary>
    private sealed class Ship
    {
        public readonly BlockGrid Blocks = IntegrationTests.Blocks.Grid(IntegrationTests.Blocks.Box(11, 3, 3));
        public readonly BlockCatalog Catalog = IntegrationTests.Blocks.Catalog();
        public readonly AirMap Air;
        public readonly PipeGrid Grid = new();
        public readonly PipeMap Map;
        public readonly GasMix Spilled = new(IntegrationTests.Blocks.Substances);

        public Ship()
        {
            for (int y = 1; y <= 3; y++) for (int z = 1; z <= 3; z++) Blocks[new(6, y, z)] = new Block(Blocks.TypeOf("Structure"), BlockSide.Down);
            Air = new AirMap(Blocks, Catalog, v => GasMix.Filling(IntegrationTests.Blocks.Substances, v, IntegrationTests.Blocks.Air.Breathable, Normal, Normal));
            Map = new PipeMap(Grid, Find, IntegrationTests.Blocks.Substances);
        }

        public static PipePartPrototype? Find(string id) => IntegrationTests.Blocks.Protos.TryIndex<PipePartPrototype>(id);

        public PipePart Put(int x, string part, BlockSide facing = BlockSide.East, bool on = true, int z = 2)
        {
            var changed = Grid.Place(new(x, 2, z), Find(part)!, facing, Find);
            Assert.NotEmpty(changed);
            changed[0].On = on;
            Map.Changed(changed, null);
            return changed[0];
        }

        public void Line(int from, int to, string part) { for (int x = from; x <= to; x++) Put(x, part); }

        public (GasMix Gas, GasMix Others) Cut(PipePart part)
        {
            var beside = Enumerable.Range(0, 6).Select(s => Grid.Joined(part, (BlockSide)s)).OfType<PipePart>().ToList();
            Grid.Remove(part.Cell, part.Carries);
            return Map.Changed(beside, part);
        }

        public void Run(double seconds)
        {
            for (int i = 0; i < (int)Math.Round(seconds * 10); i++)
                PipeFlow.Step(Map, Blocks, Catalog, Air, IntegrationTests.Blocks.Air, new GasMix(IntegrationTests.Blocks.Substances), 0.1, (_, litres) => Spilled.Add(litres));
        }

        public PipeNet Net(PipePart part) => Map.NetOf(part)!;
        public double Room(int x, string gas) => Air.Zones.Where(z => z.Cells.Any(c => x < 6 ? c.X < 6 : c.X > 6)).Sum(z => z.Gas[gas]);
        /// <summary>Water that is liquid or has evaporated.</summary>
        public double Water => Litres("Water") + Litres("WaterVapor") * 0.000762;
        public double Litres(string id) => Map.Nets.Sum(n => n[id]) + Air.Zones.Sum(z => z.Gas[id]) + Spilled[id];
    }

    [Fact]
    public void EveryPartLoads() => Assert.All(
        ["GasPipe", "GasValve", "GasPump", "CarbonDioxideFilter", "GasTank", "Vent", "LiquidPipe", "LiquidValve", "LiquidPump", "LiquidTank", "GasRadiator", "GasHeater", "LiquidRadiator", "LiquidHeater", "InsulatedLiquidPipe", "PowderPipe", "PowderFeeder", "PowderHopper"],
        id => Assert.NotNull(Ship.Find(id)));

    [Fact]
    public void JoinedPipesAreOneContainerAndKindsNeverMix()
    {
        var ship = new Ship();
        ship.Line(1, 5, "GasPipe");
        ship.Line(1, 5, "LiquidPipe");
        Assert.Equal(2, ship.Map.Nets.Count);
        Assert.All(ship.Map.Nets, n => Assert.Equal((5, 150.0), (n.Parts.Count, n.Volume)));
    }

    [Fact]
    public void SplittingAndJoiningKeepsEverything()
    {
        var ship = new Ship();
        ship.Line(1, 5, "LiquidPipe");
        var first = ship.Grid.At(new(1, 2, 2), SubstanceState.Liquid)!;
        ship.Net(first).Add("Water", 100);
        ship.Net(first).Add("Oxygen", 50);

        var middle = ship.Grid.At(new(3, 2, 2), SubstanceState.Liquid)!;
        var (gas, others) = ship.Cut(middle);
        Assert.Equal(2, ship.Map.Nets.Count);
        Assert.All(ship.Map.Nets, n => Assert.Equal((40.0, 20.0), (n["Water"], n["Oxygen"])));
        Assert.Equal((20.0, 10.0), (others["Water"], gas["Oxygen"]));

        ship.Put(3, "LiquidPipe"); // the ends left open join again
        var net = Assert.Single(ship.Map.Nets);
        Assert.Equal((80.0, 40.0, 5), (net["Water"], net["Oxygen"], net.Parts.Count));
    }

    [Theory]
    [InlineData("GasValve")]
    [InlineData("GasPump")]
    public void ADeviceAlwaysSeparatesTwoNets(string device)
    {
        var ship = new Ship();
        var behind = ship.Put(1, "GasPipe");
        var part = ship.Put(2, device);
        var ahead = ship.Put(3, "GasPipe");
        Assert.True(part.On);
        Assert.NotSame(ship.Net(behind), ship.Net(ahead));
        Assert.Same(ship.Net(ahead), ship.Map.Ahead(part));
    }

    [Fact]
    public void AnOpenValveEvensOutThePressureAndAShutOneDoesNot()
    {
        var ship = new Ship();
        var tank = ship.Put(1, "GasTank");
        var valve = ship.Put(2, "GasValve", on: false);
        var pipe = ship.Put(3, "GasPipe");
        ship.Net(tank).Add("Oxygen", 1000);
        ship.Run(1);
        Assert.Equal(0.0, ship.Net(pipe).Gas.Total);
        valve.On = true;
        ship.Run(5);
        Assert.Equal(ship.Net(tank).Pressure(Normal), ship.Net(pipe).Pressure(Normal), 0.1);
        Assert.Equal(1000.0, ship.Litres("Oxygen") - ship.Room(1, "Oxygen") - ship.Room(9, "Oxygen"), 1e-6);
    }

    [Fact]
    public void APumpPushesAgainstPressureUpToItsLimit()
    {
        var ship = new Ship();
        var from = ship.Put(1, "GasTank");
        ship.Put(2, "GasPump");
        var to = ship.Put(3, "GasPipe");
        ship.Net(from).Add("Oxygen", 5000);
        ship.Run(0.5);
        Assert.Equal(200.0, ship.Net(to)["Oxygen"], 1e-6); // 400 L a second
        ship.Run(5);
        Assert.Equal(1000.0, ship.Net(to).Pressure(Normal), 0.01);
    }

    [Fact]
    public void AFilterTakesOnlyItsGas()
    {
        var ship = new Ship();
        var stale = ship.Put(1, "GasTank");
        ship.Put(2, "CarbonDioxideFilter");
        var to = ship.Put(3, "GasTank");
        ship.Net(stale).Add("Nitrogen", 400);
        ship.Net(stale).Add("CarbonDioxide", 50);
        ship.Run(2);
        Assert.Equal((50.0, 0.0), (ship.Net(to)["CarbonDioxide"], ship.Net(to)["Nitrogen"]));
        Assert.Equal((0.0, 400.0), (ship.Net(stale)["CarbonDioxide"], ship.Net(stale)["Nitrogen"]));
    }

    [Fact]
    public void VentsAndAPumpCarryAirThroughAWall()
    {
        var ship = new Ship();
        ship.Put(3, "Vent", BlockSide.Down);
        ship.Put(4, "GasPump");
        ship.Line(5, 7, "GasPipe");
        ship.Put(8, "Vent", BlockSide.Down);
        double oxygen = ship.Litres("Oxygen"), west = ship.Room(1, "Oxygen"), east = ship.Room(9, "Oxygen");
        ship.Run(20);
        double moved = ship.Room(9, "Oxygen") - east;
        Assert.InRange(moved, 1000.0, 1700.0); // a fifth of 400 L a second for 20 s is 1,680
        Assert.True(ship.Room(1, "Oxygen") < west - 1000.0);
        Assert.Equal(oxygen, ship.Litres("Oxygen"), 1e-6);
    }

    [Fact]
    public void ABrokenPipeLeaksIntoItsOwnRoom()
    {
        var ship = new Ship();
        ship.Line(1, 7, "GasPipe");
        var last = ship.Grid.At(new(7, 2, 2), SubstanceState.Gas)!;
        var kept = ship.Grid.At(new(5, 2, 2), SubstanceState.Gas)!;
        ship.Net(kept).Add("CarbonDioxide", 700);
        ship.Run(5);
        Assert.Equal(700.0, ship.Net(kept)["CarbonDioxide"], 1e-6); // whole, so nothing leaks

        ship.Cut(ship.Grid.At(new(6, 2, 2), SubstanceState.Gas)!); // the piece inside the wall
        Assert.Equal(2, ship.Map.Nets.Count);
        ship.Run(120);
        Assert.InRange(ship.Room(1, "CarbonDioxide"), 480.0, 500.0); // five of seven parts in the west
        Assert.InRange(ship.Room(9, "CarbonDioxide"), 90.0, 100.0);
        Assert.NotNull(last);
    }

    [Fact]
    public void LiquidRunsOutOfABrokenPipeAndNoneIsLost()
    {
        var ship = new Ship();
        ship.Line(1, 3, "LiquidPipe");
        var pipe = ship.Grid.At(new(1, 2, 2), SubstanceState.Liquid)!;
        ship.Net(pipe).Add("Water", 60);
        ship.Spilled.Add(ship.Cut(ship.Grid.At(new(3, 2, 2), SubstanceState.Liquid)!).Others);
        ship.Run(1);
        Assert.Equal(20.0 + 20.0, ship.Spilled["Water"], 0.01); // the broken piece's own, then 20 L a second
        ship.Run(5);
        Assert.Equal(0.0, ship.Net(pipe)["Water"]);
        Assert.InRange(ship.Spilled["Water"], 59.9, 60.0); // a little evaporates
        Assert.Equal(60.0, ship.Water, 1e-6);
    }

    [Fact]
    public void AirInALiquidNetIsACushion()
    {
        var ship = new Ship();
        var tank = ship.Put(1, "LiquidTank");
        ship.Put(2, "LiquidPump");
        var to = ship.Put(3, "LiquidPipe");
        ship.Net(tank).Add("Water", 400);
        ship.Net(to).Add("Nitrogen", 30);
        Assert.Equal(Normal, ship.Net(to).Pressure(Normal), 0.01);
        ship.Run(0.5);
        Assert.Equal(10.0, ship.Net(to)["Water"], 0.05);
        Assert.Equal(Normal * 30 / 20, ship.Net(to).Pressure(Normal), 2.0); // and a little vapor
        ship.Run(20);
        Assert.Equal(1000.0, ship.Net(to).Pressure(Normal), 0.1);
        Assert.True(ship.Net(to)["Water"] < 30);
    }

    [Fact]
    public void AValveLetsLiquidThroughUntilThePressuresMeet()
    {
        var ship = new Ship();
        var full = ship.Put(1, "LiquidTank");
        ship.Put(2, "LiquidValve");
        var to = ship.Put(3, "LiquidTank");
        ship.Net(full).Add("Water", 300);
        ship.Net(full).Add("Nitrogen", 800);
        ship.Net(to).Add("Nitrogen", 500);
        ship.Run(20);
        Assert.Equal(ship.Net(full).Pressure(Normal), ship.Net(to).Pressure(Normal), 0.5);
        Assert.InRange(ship.Net(to)["Water"], 50.0, 250.0);
        Assert.Equal(300.0, ship.Water, 1e-6);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(150, 10)] // 30% of the tank
    [InlineData(310, 0)]
    public void IceSlowsADeviceAndThenBlocksIt(double ice, double expected)
    {
        var ship = new Ship();
        var tank = ship.Put(1, "LiquidTank");
        ship.Put(2, "LiquidPump");
        var to = ship.Put(3, "LiquidTank");
        ship.Net(tank).Add("Water", 100);
        ship.Net(tank).Add("Ice", ice);
        ship.Net(tank).Temperature = 0; // where both last
        ship.Run(1);
        Assert.Equal(expected, ship.Net(to)["Water"], 1.0); // the pump holds a little room of its own
    }

    [Fact]
    public void PipesSurviveTheWire()
    {
        var world = World.Create();
        var ship = new Ship();
        ship.Line(1, 3, "GasPipe");
        ship.Put(4, "GasValve", on: false);
        var writer = new NetDataWriter();
        EntityComponentHelper.SerializeComponentDynamic(world.Create(new PipeGridComponent { Grid = ship.Grid }), typeof(PipeGridComponent), writer);
        var reader = new NetDataReader(writer.CopyData());
        var read = ((PipeGridComponent)EntityComponentHelper.ReadComponentBoxed(typeof(PipeGridComponent), reader)).Grid;
        World.Destroy(world);
        Assert.Equal((0, 4), (reader.AvailableBytes, read.Parts.Count));
        var valve = read.At(new(4, 2, 2), SubstanceState.Gas)!;
        Assert.Equal(("GasValve", BlockSide.East, false), (valve.Part, valve.Facing, valve.On));
        Assert.Equal(3, read.Joined(valve, BlockSide.West)!.X);

        var sent = new PipeChangedMessage { GridNetId = 9, X = -4, Y = 2, Z = 70000, Part = "GasPipe", Carries = 1, Ends = 12, Facing = 3, On = true };
        writer.Reset();
        sent.Serialize(writer);
        var got = new PipeChangedMessage();
        got.Deserialize(new NetDataReader(writer.CopyData()));
        Assert.Equal(sent, got);
    }
}

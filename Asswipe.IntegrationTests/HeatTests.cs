using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Pipes;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Pipes;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Heat in rooms and pipes: nothing is made or lost, it passes at its real speed, and water freezes and boils where it should.</summary>
public sealed class HeatTests
{
    private const double Normal = 101.325;
    private const double Hour = 3600.0;

    /// <summary>A sealed room of 4 x 3 x 3 m, x 1-4, with open space from x 6 on. Pipes run along x at y 2, z 2.</summary>
    private sealed class Ship
    {
        public readonly BlockGrid Blocks = IntegrationTests.Blocks.Grid(IntegrationTests.Blocks.Box(4, 3, 3));
        public readonly BlockCatalog Catalog = IntegrationTests.Blocks.Catalog();
        public readonly AirMap Air;
        public readonly PipeGrid Grid = new();
        public readonly PipeMap Map;
        public double Volume = 30;

        public Ship()
        {
            Air = new AirMap(Blocks, Catalog, v => GasMix.Filling(IntegrationTests.Blocks.Substances, v, IntegrationTests.Blocks.Air.Breathable, Normal, Normal));
            Map = new PipeMap(Grid, Find, IntegrationTests.Blocks.Substances);
        }

        /// <summary>The shipped parts, and a bare pipe as thick as the test wants.</summary>
        private PipePartPrototype? Find(string id) => id == "Bare"
            ? new PipePartPrototype { ID = id, Carries = Shared.Prototypes.Body.SubstanceState.Liquid, Volume = (float)Volume }
            : IntegrationTests.Blocks.Protos.TryIndex<PipePartPrototype>(id);

        public PipePart Put(int x, string part, BlockSide facing = BlockSide.East, int z = 2)
        {
            var changed = Grid.Place(new(x, 2, z), Find(part)!, facing, Find);
            Map.Changed(changed, null);
            return changed[0];
        }

        /// <summary>One piece of pipe with both ends shut, so only heat gets out.</summary>
        public PipeNet Closed(int x, string part, double water, double temperature)
        {
            var net = Map.NetOf(Put(x, part))!;
            net.Add("Water", water);
            net.Temperature = temperature;
            return net;
        }

        public void Warm(double seconds, double step = 1.0)
        {
            for (double t = 0; t < seconds; t += step)
                PipeHeat.Step(Map, Blocks, Catalog, Air, null, IntegrationTests.Blocks.Air, IntegrationTests.Blocks.Rules, new(new GasMix(IntegrationTests.Blocks.Substances), -270), step);
        }

        public void Flow(double seconds)
        {
            for (int i = 0; i < (int)Math.Round(seconds * 10); i++)
                PipeFlow.Step(Map, Blocks, Catalog, Air, IntegrationTests.Blocks.Air, new GasMix(IntegrationTests.Blocks.Substances), 0.1, (_, _) => { });
        }

        public AirZone Room => Assert.Single(Air.Zones);
        public double Heat => Map.Nets.Sum(n => n.Heat) + Air.Zones.Sum(z => z.Gas.Heat);
    }

    private static double Kg(PipeNet net) => net["Water"] + net["Ice"] * 0.917 + net["WaterVapor"] * 0.000762;

    private static SubstanceStates Water => Blocks.Substances.StatesOf("Water")!;

    [Fact]
    public void WarmAirPressesHarder()
    {
        var room = new Ship().Room;
        room.Gas.Temperature = 100;
        Assert.Equal(131.2, room.Pressure(Normal), 0.1);
    }

    [Fact]
    public void MovingGasTakesItsHeatAlong()
    {
        GasMix hot = new(Blocks.Substances, 100), cold = new(Blocks.Substances, 0);
        hot.Add("Nitrogen", 1000);
        cold.Add("Nitrogen", 3000);
        double heat = hot.Heat + cold.Heat;
        cold.Add(hot.Take(1));
        Assert.Equal((25.0, heat), (Math.Round(cold.Temperature, 9), cold.Heat));
    }

    [Theory]
    [InlineData(100, 101.3, 0.1)]
    [InlineData(73, 35.4, 1)] // about the pressure on Everest
    [InlineData(20, 2.34, 0.05)]
    [InlineData(0, 0.61, 0.05)]
    public void VaporPressesAsMuchAsRealWaterVapor(double temperature, double pressure, double off)
    {
        double litres = Water.MostVapor(temperature, Normal) / Water.Vapor!.KgPerLitre;
        Assert.Equal(pressure, litres * Warmth.Kelvin(temperature) / Warmth.Kelvin(15) * Normal, off);
    }

    [Fact]
    public void AHalfEmptySealedPipeStaysLiquid()
    {
        var ship = new Ship();
        var net = ship.Closed(3, "LiquidPipe", 20, 20);
        ship.Flow(1);
        Assert.Equal(0.0, net["Ice"]);
        Assert.InRange(net["WaterVapor"] * 0.762, 0.1, 0.2); // grams in 10 L
        Assert.InRange(net.Temperature, 19.9, 20.0);
    }

    [Fact]
    public void WaterThatKeepsLosingItsVaporBoilsAwayInPartAndFreezes()
    {
        var net = new Ship().Closed(3, "LiquidPipe", 1, 20);
        double gone = 0;
        for (int i = 0; i < 5000 && net["Water"] > 0; i++)
        {
            gone += net.Gas.Take(0.9).Total * 0.000762;
            net.Settle(Normal);
        }
        Assert.Equal(0.0, net["Water"]);
        Assert.InRange(gone, 0.13, 0.17);
        Assert.Equal(1.0, gone + Kg(net), 1e-6);
    }

    [Fact]
    public void FreezingAndMeltingTakeTheHeatOfTheIceAndLoseNothing()
    {
        var net = new Ship().Closed(3, "LiquidPipe", 10, 20);
        net.Settle(Normal);
        double heat = net.Heat, temperature = net.Temperature;
        net.Warm(-(10 * 4.19 * 20 + 5 * 334));
        net.Settle(Normal);
        Assert.Equal(0.0, net.Temperature, 1e-6);
        Assert.Equal(5.0, net["Water"], 0.02);
        Assert.Equal(5.0 / 0.917, net["Ice"], 0.02);
        Assert.Equal(heat - (10 * 4.19 * 20 + 5 * 334), net.Heat, 1e-6);
        net.Warm(10 * 4.19 * 20 + 5 * 334);
        net.Settle(Normal);
        Assert.Equal(temperature, net.Temperature, 1e-6);
        Assert.Equal((0.0, 10.0), (net["Ice"], Math.Round(Kg(net), 9)));
    }

    [Fact]
    public void HeatingASealedPipeBuildsPressure()
    {
        var net = new Ship().Closed(3, "LiquidPipe", 15, 120);
        net.Settle(Normal);
        Assert.InRange(net.Pressure(Normal), 180, 210); // real water at 120 C: 199 kPa
        Assert.True(net.VaporShare > 0.4);
    }

    [Fact]
    public void APipeWarmsAsMuchAsTheRoomCools()
    {
        var ship = new Ship();
        ship.Volume = 7.854; // 10 cm wide
        ship.Room.Gas.Temperature = 20;
        var net = ship.Closed(3, "Bare", 7.8, 80);
        double heat = ship.Heat;
        ship.Warm(0.5 * Hour);
        Assert.InRange(net.Temperature, 60, 76);
        Assert.True(ship.Room.Gas.Temperature > 22);
        Assert.Equal(heat, ship.Heat, 1e-6);
        ship.Warm(100 * Hour, 60);
        Assert.Equal(net.Temperature, ship.Room.Gas.Temperature, 0.05);
        Assert.Equal(heat, ship.Heat, 1e-6);
    }

    [Fact]
    public void ATenCentimetrePipeTakesThreeHoursToFollowTheRoom()
    {
        var ship = new Ship { Volume = 7.854 };
        var net = ship.Closed(3, "Bare", 7.8, 45);
        double hours = 0;
        for (; net.Temperature > 25; hours += 1.0 / 60)
        {
            ship.Room.Gas.Temperature = 15; // a much bigger room
            ship.Warm(60, 60);
        }
        Assert.InRange(hours, 2.5, 3.5);
    }

    [Theory]
    [InlineData("Bare", 7.854, 9, 11)] // 10 cm
    [InlineData("Bare", 0.314, 1.7, 2.3)] // 2 cm
    [InlineData("LiquidRadiator", 2, 0.35, 0.5)] // about 25 minutes
    public void WaterInSpaceFreezesAtItsRealSpeed(string part, double litres, double least, double most)
    {
        var ship = new Ship { Volume = litres };
        var net = ship.Closed(9, part, litres * 0.99, 20);
        double hours = 0;
        for (; net["Water"] > 0 && hours < 100; hours += 10 / Hour) ship.Warm(10, 10);
        Assert.InRange(hours, least, most);
    }

    [Theory]
    [InlineData(600, 20, 13)]
    [InlineData(600, 100, 11)]
    [InlineData(20, 20, 0)]
    public void AHundredKilowattsOfHeatGiveAsMuchPowerAsTheDesignSays(double hot, double cold, double power) =>
        Assert.Equal(power, 100 * HeatPower.Share(hot, cold, 0.2), 0.5);

    [Fact]
    public void GeneratorPlatesTurnHeatIntoPowerAndLoseNone()
    {
        var ship = new Ship();
        // Two lines side by side. Only the plates touch, and they don't join.
        PipeNet Line(string kind, int z, BlockSide facing, int tank, double temperature)
        {
            var plate = ship.Put(9, kind, facing, z);
            var net = ship.Map.NetOf(ship.Put(tank, "LiquidTank", z: z))!;
            net.Add("Water", 400);
            net.Temperature = temperature;
            Assert.Same(net, ship.Map.Ahead(plate));
            return net;
        }
        var (hot, cold) = (Line("LiquidGeneratorPlate", 2, BlockSide.East, 10, 90), Line("LiquidGeneratorPlate", 3, BlockSide.West, 8, 10));
        double before = hot.Heat + cold.Heat;

        double could = HeatPower.Step(ship.Map, 0, 1);
        Assert.InRange(could, 0.55, 0.62); // 13.6 kW cross, and 4.4% of it can be power
        Assert.Equal(before, hot.Heat + cold.Heat, 1e-6);

        double made = 0;
        for (int i = 0; i < 600; i++) made += Math.Min(0.25, HeatPower.Step(ship.Map, 0.25, 1));
        Assert.Equal(before - made, hot.Heat + cold.Heat, 1e-3);
        Assert.Equal(150, made, 1e-6);
        Assert.True(hot.Temperature < 88 && cold.Temperature > 12);

        ship.Map.Changed([], ship.Grid.Remove(new(9, 2, 3), Shared.Prototypes.Body.SubstanceState.Liquid));
        Assert.Equal(0.0, HeatPower.Step(ship.Map, 1, 1));
    }

    [Fact]
    public void ARadiatorCoolsWhatHasComeThroughIt()
    {
        var ship = new Ship();
        var hot = ship.Closed(7, "InsulatedLiquidPipe", 20, 60);
        ship.Put(8, "LiquidRadiator");
        var cold = ship.Closed(9, "InsulatedLiquidPipe", 20, 60);
        ship.Warm(600);
        Assert.InRange(cold.Temperature, 40, 58);
        Assert.InRange(hot.Temperature, 59, 60);
    }

    [Fact]
    public void AHeaterWarmsWhileItIsOnAndLetsWaterThroughEitherWay()
    {
        var ship = new Ship();
        var from = ship.Closed(1, "LiquidTank", 300, 10);
        from.Add("Nitrogen", 400);
        var heater = ship.Put(2, "LiquidHeater");
        var to = ship.Closed(3, "LiquidTank", 10, 10);
        heater.On = false;
        ship.Flow(5);
        ship.Warm(60);
        Assert.True(to["Water"] > 50);
        Assert.InRange(to.Temperature, 9.9, 10.2);

        heater.On = true;
        double before = to.Heat;
        ship.Warm(60);
        Assert.Equal(300, to.Heat - before, 10.0); // 5 kW for a minute, and a little from the room
        ship.Warm(100 * Hour, 60);
        Assert.InRange(to.Temperature, 58, 60.1);
    }

    [Fact]
    public void AFrozenBrokenPipeHoldsItsIce()
    {
        var ship = new Ship();
        ship.Put(3, "LiquidPipe");
        ship.Put(4, "LiquidPipe");
        var last = ship.Grid.At(new(4, 2, 2), Shared.Prototypes.Body.SubstanceState.Liquid)!;
        var net = ship.Map.NetOf(last)!;
        net.Add("Ice", 40);
        net.Temperature = -10;
        ship.Grid.Remove(last.Cell, last.Carries);
        ship.Map.Changed([ship.Grid.At(new(3, 2, 2), last.Carries)!], last);
        ship.Flow(5);
        Assert.Equal(20.0, Assert.Single(ship.Map.Nets)["Ice"], 1e-6);
    }
}

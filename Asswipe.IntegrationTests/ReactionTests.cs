using Arch.Core;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.EntityEffects.Conditions;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Reactions;
using Asswipe.Shared.YAML;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Reactions: which are possible, how fast they go, and that nothing is lost.</summary>
public sealed class ReactionTests
{
    private const double Normal = 101.325;

    /// <summary>A flask with whatever a test puts in it. Everything in it is a litre-for-litre fluid.</summary>
    private sealed class Flask(double temperature = 20, double capacity = 10) : IReactive
    {
        public readonly Dictionary<string, double> Holds = new();
        private int _version;
        public IEnumerable<string> Kinds => Holds.Keys;
        public int KindsVersion => _version;
        public double this[string id] => Holds.GetValueOrDefault(id);
        public void Add(string id, double litres)
        {
            if (!Holds.ContainsKey(id)) _version++;
            Holds[id] = this[id] + litres;
            Assert.True(Holds[id] > -1e-9, $"{Holds[id]} L of {id}");
            if (Holds[id] <= 1e-12) { Holds.Remove(id); _version++; }
        }
        public double Temperature { get; private set; } = temperature;
        public double Pressure { get; set; } = Normal;
        public double HeatCapacity => capacity;
        public void Warm(double heat) => Temperature += heat / capacity;
    }

    private static ReactionCatalog Catalog(params ReactionPrototype[] reactions)
    {
        var protos = new PrototypeManager(World.Create(), new Asswipe.Shared.Engine.ComponentRegistry());
        protos._dataPrototypes[typeof(FluidPrototype)] = new[] { "A", "B", "C", "Red", "Blue" }
            .ToDictionary(id => id, id => (IPrototype)new FluidPrototype { ID = id, Tags = id is "Red" or "Blue" ? ["Paint"] : [] });
        protos._dataPrototypes[typeof(ReactionPrototype)] = reactions.ToDictionary(r => r.ID, r => (IPrototype)r);
        return new ReactionCatalog(protos, new SubstanceCatalog(protos));
    }

    private static ReactionPrototype Turns(string id, string from, string to, float rate = 1f) => new() { ID = id, Needs = new() { [from] = 1 }, Makes = new() { [to] = 1 }, Rate = rate };

    [Fact]
    public void TheShippedReactionsHaveNoMistakes()
    {
        var catalog = new ReactionCatalog(Blocks.Protos, Blocks.Substances);
        Assert.Empty(catalog.Problems);
        Assert.Empty(catalog.Among(["Oxygen", "Nitrogen", "CarbonDioxide"])); // air costs nothing
        Assert.Equal("HydrogenBurns", Assert.Single(catalog.Among(["Nitrogen", "Oxygen", "Hydrogen"])).Kind.ID);
        Assert.Equal("AcidDilutes", Assert.Single(catalog.Among(["Water", "HydrochloricAcid"])).Kind.ID);
    }

    [Fact]
    public void MistakesAreFoundAndLeftOut()
    {
        var typo = Turns("Typo", "A", "Bee");
        var heavy = new ReactionPrototype { ID = "Heavy", Needs = new() { ["A"] = 1 }, Makes = new() { ["B"] = 2 } };
        var catalog = Catalog(typo, heavy);
        Assert.Equal(2, catalog.Problems.Count);
        Assert.Equal("Heavy", Assert.Single(catalog.Among(["A"])).Kind.ID);
    }

    [Fact]
    public void ATagTakesAnyFluidThatHasIt()
    {
        var catalog = Catalog(new ReactionPrototype { ID = "Dries", Needs = new() { ["Paint"] = 1 }, Makes = new() { ["C"] = 1 } });
        Assert.Equal("Red", Assert.Single(catalog.Among(["Red", "A"])).Needs[0].Id);
        Assert.Equal(2, catalog.Among(["Red", "Blue"]).Length);
        Assert.Empty(catalog.Among(["A"]));
    }

    [Fact]
    public void ReactionsThatWantTheSameThingShareIt()
    {
        var flask = new Flask();
        flask.Add("A", 10);
        Reactor.Step(flask, new ReactionState(), Catalog(Turns("One", "A", "B"), Turns("Two", "A", "C")), Normal, 1);
        Assert.Equal((0.0, 5.0, 5.0), (flask["A"], flask["B"], flask["C"]));
    }

    [Fact]
    public void OneFluidAloneCanReact()
    {
        var flask = new Flask();
        flask.Add("A", 10);
        var state = new ReactionState();
        var catalog = Catalog(Turns("Spoils", "A", "B", 0.1f));
        Reactor.Step(flask, state, catalog, Normal, 1);
        Assert.Equal((9.0, 1.0), (Math.Round(flask["A"], 5), Math.Round(flask["B"], 5)));
    }

    [Fact]
    public void HeatAndPressureSpeedItUpToALimit()
    {
        var kind = Turns("Fast", "A", "B");
        (kind.DoublesEvery, kind.PressurePower, kind.MostSpeed, kind.MinTemperature, kind.MaxPressure) = (10, 1, 8, 0, 500);
        var reaction = Catalog(kind).Among(["A"])[0];
        Assert.Equal(1.0, reaction.Speed(20, Normal, Normal, false), 1e-9);
        Assert.Equal(4.0, reaction.Speed(40, Normal, Normal, false), 1e-9);
        Assert.Equal(8.0, reaction.Speed(200, Normal, Normal, false), 1e-9);
        Assert.Equal(0.5, reaction.Speed(20, Normal / 2, Normal, false), 1e-6);
        Assert.Equal(0.0, reaction.Speed(-1, Normal, Normal, false));
        Assert.Equal(0.0, reaction.Speed(20, 600, Normal, false));
    }

    [Fact]
    public void ItNeverWarmsPastItsOwnTop()
    {
        var kind = Turns("Hot", "A", "B");
        (kind.Heat, kind.HeatsTo) = (100, 80);
        var flask = new Flask();
        flask.Add("A", 1000);
        var state = new ReactionState();
        var catalog = Catalog(kind);
        for (int i = 0; i < 20; i++) Reactor.Step(flask, state, catalog, Normal, 1);
        Assert.Equal(80.0, flask.Temperature, 1e-6);
        Assert.Equal(1000.0, flask["A"] + flask["B"], 1e-6);
    }

    [Fact]
    public void HydrogenInARoomBurnsAfterASparkAndHeatsIt()
    {
        var catalog = new ReactionCatalog(Blocks.Protos, Blocks.Substances);
        var air = new AirMap(Blocks.Grid(Blocks.Box(4, 3, 5)), Blocks.Catalog(), v => GasMix.Filling(Blocks.Substances, v, Blocks.Air.Breathable, Normal, Normal));
        var zone = air.Zones.MaxBy(z => z.Volume)!;
        double each = 1000.0 * zone.Volume / 60; // as 1,000 L in 60 m3
        zone.Gas.Add("Hydrogen", each);
        double oxygen = zone.Gas["Oxygen"], kg = Weight(zone);
        var falls = new GasMix(Blocks.Substances);
        var mix = new ReactiveZone(zone, Blocks.Substances, falls, Normal);

        Reactor.Step(mix, zone.Reacting, catalog, Normal, 1);
        Assert.Equal(each, zone.Gas["Hydrogen"]); // too cold by itself
        Assert.True(Reactor.Start(mix, zone.Reacting, catalog, "Spark"));
        for (int i = 0; i < 40; i++) Reactor.Step(mix, zone.Reacting, catalog, Normal, 0.5);

        Assert.True(zone.Gas["Hydrogen"] < 1);
        Assert.Equal(oxygen - each / 2, zone.Gas["Oxygen"], 1.0);
        Assert.Equal(kg, Weight(zone), kg * 0.001);
        Assert.InRange(zone.Gas.Temperature - 15, 180, 200);
        Assert.InRange(zone.Pressure(Normal), 160, 180);
        Assert.False(Reactor.Start(mix, zone.Reacting, catalog, "Spark"));

        static double Weight(AirZone zone) => zone.Gas.Litres.Sum(l => l.Value * Blocks.Substances[l.Key].KgPerLitre);
    }

    [Fact]
    public void EffectsCanAskForHeatAndPressure()
    {
        var args = new EntityEffectArgs(Entity.Null, Temperature: 200, Pressure: 50);
        Assert.True(new TemperatureBetween { Min = 60 }.Holds(args));
        Assert.False(new TemperatureBetween { Max = 60 }.Holds(args));
        Assert.False(new PressureBetween { Min = 60 }.Holds(args));
    }

    [Fact]
    public void AReactionSurvivesTheWire()
    {
        var sent = new ReactionMessage { GridNetId = 9, X = -4, Y = 2, Z = 70000, Reaction = "HydrogenBurns", Seconds = 0.5f, Temperature = 300, Pressure = 150 };
        var writer = new NetDataWriter();
        sent.Serialize(writer);
        var got = new ReactionMessage();
        got.Deserialize(new NetDataReader(writer.CopyData()));
        Assert.Equal(sent, got);
    }
}

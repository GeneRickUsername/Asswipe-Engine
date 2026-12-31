using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Breathing: what lungs get from the air, what they do to a room, and what ends up in the blood.</summary>
public sealed class BreathTests : IClassFixture<BreathRun>
{
    private const float Normal = 101.325f;
    private static readonly LungPrototype Human = new();
    private readonly ScenarioRun _run;

    public BreathTests(BreathRun fixture) => _run = fixture.Run;

    private static Lung[] Pair(float left = 1f, float right = 1f) => [new(Human, left), new(Human, right)];
    private static Air Good(float pressure = Normal) => Air.Of(pressure, 15f, Blocks.Air.Breathable);
    private static float Solubility(string gas) => gas == "CarbonDioxide" ? 0.57f : 0f;

    private static (AirMap Map, AirZone Zone) Room()
    {
        var map = new AirMap(Blocks.Grid(Blocks.Box(5, 3, 4)), Blocks.Catalog(), v => GasMix.Filling(Blocks.Substances, v, Blocks.Air.Breathable, Normal, Normal));
        return (map, map.Zones.MaxBy(z => z.Volume)!);
    }

    private static Air In(AirZone zone) => Air.Of((float)zone.Pressure(Normal), 15f, zone.Gas.Litres.ToDictionary(g => g.Key, g => (float)g.Value));

    [Theory]
    [InlineData(101.325, 1, 1, 1.0)]
    [InlineData(56, 1, 1, 0.62)] // 5 km up
    [InlineData(56, 0.5, 0.5, 0.31)]
    [InlineData(101.325, 1, 0, 0.5)] // one lung gone
    [InlineData(20, 1, 1, 0.0)]
    [InlineData(0, 1, 1, 0.0)]
    public void ThinAirAndHurtLungsMultiply(double pressure, double left, double right, double share) =>
        Assert.Equal((float)share, Breath.Share(Pair((float)left, (float)right), Good((float)pressure)), 0.01f);

    [Fact]
    public void OxygenUsedAndCarbonDioxideMadeMatchTheLungs()
    {
        var (_, zone) = Room();
        double oxygen = zone.Gas["Oxygen"], nitrogen = zone.Gas["Nitrogen"];
        double taken = 0;
        for (int second = 0; second < 600; second++) taken += Breath.In(zone, In(zone), Pair(), Human.RestUse, 1f, 10f);
        Assert.Equal(30.0, taken, 0.01); // 0.3 L a minute for 10 minutes, ten times faster
        Assert.Equal(taken, oxygen - zone.Gas["Oxygen"], 1e-6);
        Assert.Equal(taken * 0.85, zone.Gas["CarbonDioxide"], 1e-3);
        Assert.Equal(nitrogen, zone.Gas["Nitrogen"]);
    }

    [Fact]
    public void LungsNeverTakeWhatIsNotThere()
    {
        var (_, zone) = Room();
        zone.Gas.Take(1.0);
        zone.Gas.Add("Oxygen", 1.0);
        Air before = Air.Of(Normal, 15f, new Dictionary<string, float> { ["Oxygen"] = 1f });
        Assert.Equal(1.0, Breath.In(zone, before, Pair(), 3f, 60f, 10f), 1e-6);
        Assert.Equal(0.0, zone.Gas["Oxygen"]);
    }

    [Fact]
    public void BadAirFillsTheBloodAndCleanAirClearsIt()
    {
        var blood = new FluidContainer { Capacity = 7f };
        var stale = Air.Of(Normal, 15f, new Dictionary<string, float> { ["Nitrogen"] = 0.75f, ["Oxygen"] = 0.2f, ["CarbonDioxide"] = 0.05f });
        void Breathe(Air air, int seconds) { for (int i = 0; i < seconds; i++) Breath.IntoBlood(blood, 5f, air, Pair(), 0.3f, 1f, Normal, Solubility); }
        Breathe(stale, 60);
        Assert.Equal(5f * 0.57f * 0.05f, blood.Get("CarbonDioxide"), 0.001f);
        Breathe(Good(), 60);
        Assert.Equal(0f, blood.Get("CarbonDioxide"), 0.001f);
        Assert.Equal(0f, blood.Get("Oxygen")); // the blood's saturation stands for it
    }

    [Fact]
    public void HurtLungsLeaveCarbonDioxideInTheBlood()
    {
        float After(float works)
        {
            var blood = new FluidContainer { Capacity = 7f };
            for (int i = 0; i < 120; i++) Breath.IntoBlood(blood, 5f, Good(), Pair(works, works), 3f, 1f, Normal, Solubility);
            return blood.Get("CarbonDioxide");
        }
        Assert.Equal(0f, After(1f), 1e-4f);
        Assert.True(After(0.3f) > After(0.6f) && After(0.6f) > 0.05f, $"{After(0.3f)}, {After(0.6f)}");
    }

    [Fact]
    public void OtherLungsBreatheOtherGases()
    {
        var plant = new LungPrototype { TakesIn = "CarbonDioxide", WorksAbove = 1f, StopsBelow = 0f, GivesBack = new() { ["Oxygen"] = 1f } };
        var (_, zone) = Room();
        zone.Gas.Add("CarbonDioxide", 1000);
        double oxygen = zone.Gas["Oxygen"];
        double taken = Breath.In(zone, In(zone), [new Lung(plant, 1f)], 1f, 60f, 10f);
        Assert.Equal(10.0, taken, 1e-6);
        Assert.Equal(oxygen + 10.0, zone.Gas["Oxygen"], 1e-6);
    }

    /// <summary>Seconds that a held breath lasts, at so many litres a minute.</summary>
    private static int Lasts(float wants, float outside = Normal, bool covered = false, bool awake = true)
    {
        var b = new BreathingComponent { AirShare = 0f, Wants = wants };
        int seconds = 0;
        while (seconds < 1000 && Breath.Hold(ref b, Human.RestUse, 1f, awake, covered, outside, 1f)) seconds++;
        return seconds;
    }

    [Fact]
    public void AHeldBreathLastsThreeMinutesAtRest()
    {
        Assert.InRange(Lasts(Human.RestUse), 178, 181);
        // As WalkOxygen of the limbs has it, and flailing.
        float walking = 0.03f * 60f * Human.LitresPerEffort;
        Assert.InRange(Lasts(Human.RestUse + walking), 50, 56);
        Assert.InRange(Lasts(Human.RestUse + 2.5f * walking), 24, 28);
    }

    [Fact]
    public void SpaceTakesTheBreathOfAnOpenMouth()
    {
        Assert.Equal(0, Lasts(Human.RestUse, outside: 0f));
        Assert.InRange(Lasts(Human.RestUse, outside: 0f, covered: true), 178, 181);
        Assert.Equal(0, Lasts(Human.RestUse, awake: false));
    }

    [Fact]
    public void GoodAirFillsTheLungsAgain()
    {
        var b = new BreathingComponent { Held = 0f, AirShare = 1f };
        for (int i = 0; i < 4; i++) Assert.False(Breath.Hold(ref b, Human.RestUse, 1f, true, false, Normal, 1f));
        Assert.Equal(1f, b.Held);
    }

    [Fact]
    public void TheAirArrivesAsItWasSent()
    {
        var writer = new NetDataWriter();
        new AirMessage { BodyNetId = 9, Air = Good(80f) }.Serialize(writer);
        var reader = new NetDataReader(writer.CopyData());
        var read = new AirMessage();
        read.Deserialize(reader);
        Assert.Equal((0, 9u, 80f), (reader.AvailableBytes, read.BodyNetId, read.Air.Pressure));
        Assert.Equal(Good(80f).PressureOf("Oxygen"), read.Air.PressureOf("Oxygen"));
    }

    [Fact] public void ABodyUsesUpItsRoom() { _run.Assert("load"); _run.Assert("good-air"); _run.Assert("room"); }

    [Fact] public void StaleAirGetsIntoTheBlood() => _run.Assert("stale");

    [Fact] public void WithoutAirTheBloodRunsOutOfOxygen() => _run.Assert("no-air");

    [Fact] public void SuddenVacuumHurtsLungsAndBareLimbs() => _run.Assert("burst");

    [Fact] public void AMaskSavesTheLungsAndASuitEverything() { _run.Assert("mask"); _run.Assert("suit"); _run.Assert("torn"); }

    [Fact] public void OpeningAValveLetsATankIntoTheRoom() => _run.Assert("pipes");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

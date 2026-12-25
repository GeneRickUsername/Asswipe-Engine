using System.Numerics;
using Asswipe.Client.Audio;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>How loose things and ships sound when they hit something: the numbers.</summary>
[Collection("Game")]
public sealed class CrashSoundTests
{
    private static readonly AcousticMaterialPrototype Metal = new() { ID = "Metal" }, Soil = new() { ID = "Soil" };
    private static readonly ShipMotion Still = new(default, Quaternion<double>.Identity, default, default, default);

    private static PrototypeManager Load()
    {
        var core = new Core();
        core.Initialize(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Audio"));
        return core.PrototypeManager;
    }

    [Fact]
    public void TheShippedRulesNameSoundsThatExist()
    {
        var protos = Load();
        var rules = protos.Index<ImpactRulesPrototype>(ImpactRulesPrototype.DefaultId);
        Assert.Equal(3, rules.Ship.Count);
        foreach (var ship in rules.Ship)
        {
            Assert.NotNull(protos.TryIndex<SoundPrototype>(ship.Outside.Id));
            Assert.NotNull(protos.TryIndex<SoundPrototype>(ship.Aboard.Id));
        }
        foreach (var scrape in protos.EnumeratePrototypes<AcousticMaterialPrototype>().Select(m => m.Scrape).Where(s => s.IsValid).Append(rules.ScrapeOutside).Append(rules.ScrapeAboard))
            Assert.True(protos.TryIndex<SoundPrototype>(scrape.Id) is { Loop: true }, $"'{scrape}' doesn't go on.");
        Assert.NotNull(protos.TryIndex<AcousticMaterialPrototype>(rules.DefaultObject.Id));
        Assert.NotNull(protos.TryIndex<AcousticMaterialPrototype>(rules.Body.Id));
        Assert.All(protos.EnumeratePrototypes<AcousticMaterialPrototype>(), m => Assert.True(m.Knock.IsValid, $"{m.ID} makes no sound when something hits it."));
    }

    [Fact]
    public void HarderAndHeavierIsLouderAndHeavierIsLower()
    {
        var rules = new ImpactRulesPrototype();
        Assert.True(rules.Volume(6f, 2f) > rules.Volume(2f, 2f));
        Assert.True(rules.Volume(4f, 5f) > rules.Volume(4f, 0.1f));
        Assert.Equal(1f, rules.Volume(50f, 500f), 1e-3f);
        Assert.True(rules.Pitch(50f) < 1f && rules.Pitch(0.1f) > 1f);
        Assert.True(rules.ShipVolume(20f) > rules.ShipVolume(1f) && rules.ShipPitch(5000f) < 1f);
    }

    [Fact]
    public void AFasterScrapeIsLouder()
    {
        var rules = new ImpactRulesPrototype();
        Assert.Equal(0f, rules.ScrapeLevel(0.1f));
        Assert.True(rules.ScrapeLevel(1f) > 0f && rules.ScrapeLevel(10f) > rules.ScrapeLevel(1f));
        Assert.Equal(1f, rules.ScrapeLevel(100f), 1e-3f);
    }

    [Fact]
    public void AShipBumpsCrashesOrIsWrecked()
    {
        var rules = Load().Index<ImpactRulesPrototype>(ImpactRulesPrototype.DefaultId);
        Assert.Null(rules.ShipSound(0.1f));
        Assert.Equal("ShipBump", rules.ShipSound(1f)!.Outside.Id);
        Assert.Equal("ShipCrash", rules.ShipSound(6f)!.Outside.Id);
        Assert.Equal("HullWreck", rules.ShipSound(100f)!.Aboard.Id);
    }

    [Fact]
    public void AFallingPileIsAFewSounds()
    {
        var rules = new ImpactRulesPrototype();
        var limiter = new KnockLimiter(rules);
        // Twenty in one spot are one, louder than any of them.
        var spot = Enumerable.Range(0, 20).Select(i => new Knock(new(i * 0.01, 0, 0), 0.2f, 1f, Metal, Soil)).ToList();
        var one = Assert.Single(limiter.Take(spot, default));
        Assert.InRange(one.Volume, 0.5f, 1f);
        Assert.Empty(spot);

        // Spread out, only the loudest play, and going on like that is no more than the allowance.
        limiter = new KnockLimiter(rules);
        List<Knock> Spread() => Enumerable.Range(1, 50).Select(i => new Knock(new(0, 0, i * 3), i == 40 ? 1f : 0.021f, 1f, Metal, Soil)).ToList();
        var first = limiter.Take(Spread(), new(0, 0, 120));
        Assert.Equal(rules.Burst, first.Count);
        Assert.Equal(1f, first[0].Volume);
        int played = 0;
        for (int i = 0; i < 60; i++)
        {
            limiter.Pass(1f / 60f);
            played += limiter.Take(Spread(), default).Count;
        }
        Assert.InRange(played, rules.PerSecond - 2, rules.PerSecond + 1);
    }

    [Fact]
    public void OnlyBeingStoppedIsACrash()
    {
        var flies = Still with { Velocity = new(0, 0, -20) };
        var nose = new Vector3D<double>(0, 0, -4);
        Assert.Equal(20.0, ShipCrash.SpeedLost(flies, Still, nose, out var into), 1e-6);
        Assert.Equal(-1.0, into.Z, 1e-6);
        // Lifting off, and speeding up.
        Assert.Equal(0.0, ShipCrash.SpeedLost(Still, flies, nose, out _), 1e-6);
        Assert.Equal(0.0, ShipCrash.SpeedLost(flies, flies with { Velocity = new(0, 0, -30) }, nose, out _), 1e-6);
        // Coming down on the ground while it goes along it: only the fall counts.
        Assert.Equal(3.0, ShipCrash.SpeedLost(Still with { Velocity = new(50, -3, 0) }, Still with { Velocity = new(50, 0, 0) }, nose, out into), 1e-6);
        Assert.Equal(-1.0, into.Y, 1e-6);
        // A turning one swings its nose into something.
        Assert.Equal(4.0, ShipCrash.SpeedLost(Still with { Turning = new Vector3(0, 1, 0) }, Still, nose, out _), 1e-6);
    }

    [Fact]
    public void WithoutAirOnlyWhoStandsOnItFeelsIt()
    {
        var rules = new CommRulesPrototype();
        Assert.Equal(1f, rules.SolidShare(101f, false));
        Assert.Equal(rules.Felt, rules.SolidShare(0f, true));
        Assert.Equal(0f, rules.SolidShare(0f, false));
    }
}

/// <summary>Crates, an item and a ship that hit things in the running game (Dock).</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class CrashSoundPlayTests(CrashSoundRun fixture) : IClassFixture<CrashSoundRun>
{
    [Fact] public void ACrateIsHeardWhereItLands() { fixture.Run.Assert("load"); fixture.Run.Assert("crate"); fixture.Run.Assert("rests"); }

    [Fact] public void TwoCratesHitEachOther() => fixture.Run.Assert("crates");

    [Fact] public void APileIsLimited() => fixture.Run.Assert("pile");

    [Fact] public void ADroppedItemIsHeardWhenItLands() => fixture.Run.Assert("item");

    [Fact] public void AShipIsHeardLandingAndCrashing() { fixture.Run.Assert("ship.lands"); fixture.Run.Assert("ship.outside"); fixture.Run.Assert("ship.aboard"); }

    [Fact] public void ASlidingShipScrapesUntilItStops() { fixture.Run.Assert("scrape.outside"); fixture.Run.Assert("scrape.stops"); fixture.Run.Assert("scrape.flying"); fixture.Run.Assert("scrape.aboard"); }

    [Fact] public void LiftingOffIsNoCrash() => fixture.Run.Assert("ship.lift");
}

public sealed class CrashSoundRun
{
    public readonly ScenarioRun Run = new("crash-sounds", ScenarioRun.Timeout(4));
}

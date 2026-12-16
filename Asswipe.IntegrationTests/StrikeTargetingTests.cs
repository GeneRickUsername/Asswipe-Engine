using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the strike targeting scenario once for all the strike targeting tests.</summary>
public sealed class StrikeTargetingRun
{
    public readonly ScenarioRun Run = new("strike-targeting", ScenarioRun.Timeout(8));
}

/// <summary>
/// Targeted strikes in the real game (Arena): Auto target finds each strike's vital spot (high, middle, low) within its
/// sphere of influence, a press picks the best-fitting strike of the band it wants (a middle one falls back to high, then
/// low), and the striking limb converges on the vital spot plus the strike's offset.
/// </summary>
[Trait("Category", "Integration")]
public sealed class StrikeTargetingTests : IClassFixture<StrikeTargetingRun>
{
    private readonly ScenarioRun _run;
    public StrikeTargetingTests(StrikeTargetingRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); _run.Assert("fists"); }

    [Fact] public void AutoTargetFindsAVitalSpotForEveryHandStrike() => _run.Assert("autotarget.found");

    [Fact] public void AutoTargetBandIsTheSpotsBand() => _run.Assert("autotarget.band");

    [Fact] public void AutoTargetStaysInTheSphereOfInfluence() => _run.Assert("autotarget.sphere");

    [Fact] public void PicksTheBandWanted() { _run.Assert("pick.mid"); _run.Assert("pick.high"); _run.Assert("pick.low"); }

    [Fact] public void PicksTheBestFitInTheBand() => _run.Assert("pick.best-fit");

    [Fact] public void MiddleFallsBackToHighThenLow() { _run.Assert("pick.mid-falls-back-high"); _run.Assert("pick.mid-falls-back-low"); }

    [Fact] public void APressThrowsTheBandItWants() => _run.Assert("press.mid");

    [Fact] public void AimIsTheVitalSpotPlusTheOffset() => _run.Assert("aim.offset");

    [Fact] public void StrikingHandConvergesOnTheSpot() => _run.Assert("aim.converges");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

/// <summary>The band order and best-fit pick on their own (no game).</summary>
public sealed class TargetBandsTests
{
    [Fact]
    public void FallbackOrders()
    {
        Assert.Equal(new[] { AttackHeight.Mid, AttackHeight.High, AttackHeight.Low }, TargetBands.FallbackOrder(AttackHeight.Mid));
        Assert.Equal(new[] { AttackHeight.High, AttackHeight.Mid, AttackHeight.Low }, TargetBands.FallbackOrder(AttackHeight.High));
        Assert.Equal(new[] { AttackHeight.Low, AttackHeight.Mid, AttackHeight.High }, TargetBands.FallbackOrder(AttackHeight.Low));
    }

    [Fact]
    public void PicksTheLeastMisfitInTheFirstBandThatHasAny()
    {
        var pool = new[] { (AttackHeight.High, 0.1f), (AttackHeight.Low, 0.0f), (AttackHeight.Mid, 0.3f), (AttackHeight.Mid, 0.2f) };
        Assert.Equal(3, TargetBands.PickBest(pool, x => x.Item1, x => x.Item2, AttackHeight.Mid, out var b) );
        Assert.Equal(AttackHeight.Mid, b);
        var noMid = new[] { (AttackHeight.Low, 0.0f), (AttackHeight.High, 0.4f) };
        Assert.Equal(1, TargetBands.PickBest(noMid, x => x.Item1, x => x.Item2, AttackHeight.Mid, out b));
        Assert.Equal(AttackHeight.High, b);
        Assert.Equal(0, TargetBands.PickBest(new[] { (AttackHeight.Low, 1f) }, x => x.Item1, x => x.Item2, AttackHeight.Mid, out b));
        Assert.Equal(AttackHeight.Low, b);
        Assert.Equal(-1, TargetBands.PickBest(Array.Empty<(AttackHeight, float)>(), x => x.Item1, x => x.Item2, AttackHeight.Mid, out _));
    }

    [Fact]
    public void SpotBands()
    {
        Assert.Equal(AttackHeight.High, TargetBands.SpotBand("Jaw"));
        Assert.Equal(AttackHeight.Mid, TargetBands.SpotBand("Liver"));
        Assert.Equal(AttackHeight.Low, TargetBands.SpotBand("Thigh"));
        Assert.True(TargetBands.NearestInSphere(System.Numerics.Vector3.Zero,
            new[] { ("Far", new System.Numerics.Vector3(1f, 0f, 0f)), ("Near", new System.Numerics.Vector3(0f, 0.1f, 0f)) }, 0.35f, out var spot, out _, out var off));
        Assert.Equal("Near", spot);
        Assert.Equal(-0.1f, off.Y, 4);
    }
}

using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the layers scenario once for all its tests.</summary>
public sealed class LayerRun
{
    public readonly ScenarioRun Run = new("layers", ScenarioRun.Timeout(5));
}

/// <summary>Blows and shots on a real body: see <see cref="Scenarios.LayerScenarios"/>.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class LayerPlayTests(LayerRun fixture) : IClassFixture<LayerRun>
{
    private readonly ScenarioRun _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void LayersKeepAPunchFromTheOrgansButNotABullet() { _run.Assert("punch.stays-outside"); _run.Assert("shot.goes-through"); }

    [Fact] public void HurtLayersCostALimbItsUse() { _run.Assert("cut.weakens"); _run.Assert("smash.breaks"); _run.Assert("wounds.hold-the-harm"); }

    [Fact] public void AnAxeTakesAnArmOff() => _run.Assert("axe.takes-the-arm");

    [Fact] public void ABugWearsItsShell() => _run.Assert("bug.shell");

    [Fact] public void ThePathThroughTheLayersIsCheap() => _run.Assert("hit.cheap");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, r.Detail);
}

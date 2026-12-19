using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Combat;
using System.Numerics;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>
/// Targeted strikes in the real game (Arena): picks by distance, then band (one band away, then two), drawn from the
/// shared random so the same seed replays the same picks; and a strike pose's captured limbs (a two-handed clap) all
/// converge on the vital spot plus their offsets and all land the blow.
/// </summary>
[Trait("Category", "Integration")]
public sealed class StrikeTargetingTests : IClassFixture<StrikeTargetingRun>
{
    private readonly ScenarioRun _run;
    public StrikeTargetingTests(StrikeTargetingRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); _run.Assert("fists"); _run.Assert("jab"); }

    [Fact] public void DrawsOnlyFromTheBandWanted() { _run.Assert("pick.mid"); _run.Assert("pick.high"); _run.Assert("pick.low"); }

    [Fact] public void FallsBackOneBandThenTwo() { _run.Assert("pick.one-band-away"); _run.Assert("pick.one-before-two"); _run.Assert("pick.two-bands-away"); }

    [Fact] public void SameSeedReplaysThePicks() => _run.Assert("random.replays");

    [Fact] public void DistanceComesBeforeHeight() { _run.Assert("pick.distance-first"); _run.Assert("pick.distance-far"); }

    [Fact] public void APressThrowsTheStrikeOfItsBand() => _run.Assert("press.clap");

    [Fact] public void NoBandAskedPicksTheClosestVitalsBand() { _run.Assert("closest.band"); _run.Assert("closest.follows-body"); }

    [Fact] public void NoBandAskedAimsAtTheClosestVital() => _run.Assert("closest.spot");

    [Fact] public void AskedBandSkipsTheClosestVital() => _run.Assert("closest.only-when-unasked");

    [Fact] public void StrikePoseAimsAtTheBandsVitalSpot() => _run.Assert("aim.spot");

    [Fact] public void EveryCapturedLimbConvergesOnTheSpot() => _run.Assert("aim.both-hands");

    [Fact] public void EveryCapturedLimbLandsTheBlow() => _run.Assert("sweep.both-hands");

    [Fact] public void SweepsAreRecordedForTheOverlay() => _run.Assert("sweep.recorded");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}



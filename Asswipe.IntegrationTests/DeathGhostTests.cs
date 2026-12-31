using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Dying in the real game is the same as typing <c>ghost</c>.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class DeathGhostTests : IClassFixture<DeathGhostRun>
{
    private readonly ScenarioRun _run;
    public DeathGhostTests(DeathGhostRun fixture) => _run = fixture.Run;

    [Fact] public void DeadPlayerBecomesAGhost() { _run.Assert("arena"); _run.Assert("ghost.off-while-alive"); _run.Assert("ghost.on-when-dead"); _run.Assert("ghost.leaves-the-body"); }

    [Fact] public void AGhostStaysOneUntilItRespawns() { _run.Assert("ghost.stays-after-revive"); _run.Assert("ghost.off-after-respawn"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, r.Detail);
}

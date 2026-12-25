using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The skill, talent and attribute commands in the real game, offline.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class TraitCommandTests : IClassFixture<TraitCommandRun>
{
    private readonly ScenarioRun _run;
    public TraitCommandTests(TraitCommandRun fixture) => _run = fixture.Run;

    [Fact] public void TheCommandsChangeThePlayer() { _run.Assert("arena"); _run.Assert("trait.skill"); _run.Assert("trait.talent"); _run.Assert("trait.attribute"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, r.Detail);
}

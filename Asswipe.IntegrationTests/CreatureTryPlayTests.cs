using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>"Try it" in the body part editor.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class CreatureTryPlayTests : IClassFixture<CreatureTryRun>
{
    private readonly ScenarioRun _run;
    public CreatureTryPlayTests(CreatureTryRun fixture) => _run = fixture.Run;

    [Fact] public void ItIsAliveOnTheStage() => _run.Assert("try.alive");

    [Fact] public void ItWalksOnTheFloor() { _run.Assert("try.stands"); _run.Assert("try.walks"); }

    [Fact] public void ItBendsBleedsAndFalls() { _run.Assert("try.bends"); _run.Assert("try.cut"); _run.Assert("try.drop"); }

    [Fact] public void WorkingOnItEndsIt() => _run.Assert("try.back");
}

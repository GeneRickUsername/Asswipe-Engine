using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class ClothingWorkshopRun
{
    public readonly ScenarioRun Run = new("clothing-workshop", ScenarioRun.Timeout(5));
}

/// <summary>The Clothing Workshop: pants, a flared variant of them, and a helmet over a mail coif, each saved as an entity.</summary>
[Trait("Category", "Integration")]
public sealed class ClothingWorkshopTests(ClothingWorkshopRun fixture) : IClassFixture<ClothingWorkshopRun>
{
    private readonly ScenarioRun _run = fixture.Run;

    [Fact] public void PantsAreMadeFromNumbers() { _run.Assert("pants"); _run.Assert("longer"); }

    [Fact] public void AVariantKeepsOnlyWhatIsDifferent() { _run.Assert("variant"); _run.Assert("follows"); }

    [Fact] public void AHelmetGoesOnACoif() { _run.Assert("coif"); _run.Assert("stops"); }

    [Fact] public void AModelIsPutOnTheBody() { _run.Assert("place"); _run.Assert("move"); _run.Assert("bone"); }

    [Fact] public void AModelBecomesAnEntity() => _run.Assert("entity");

    [Fact] public void NothingIsOverwrittenByAccident() => _run.Assert("taken");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.Equal(0, _run.ExitCode);
}

using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class HouseEditorRun
{
    public readonly ScenarioRun Run = new("house-editor", ScenarioRun.Timeout(5));
}

/// <summary>The house editor inside the Map Editor, on the town of Solar.yml.</summary>
[Trait("Category", "Integration")]
public sealed class HouseEditorTests(HouseEditorRun fixture) : IClassFixture<HouseEditorRun>
{
    private readonly ScenarioRun _run = fixture.Run;

    [Fact] public void AHouseIsPickedInItsTown() => _run.Assert("pick");

    [Fact] public void AChangeShowsOnEveryHouseOfTheDesign() { _run.Assert("edit"); _run.Assert("undo"); }

    [Fact] public void AHouseGetsADesignOfItsOwn() => _run.Assert("own");

    [Fact] public void ABuildingIsDesignedFromTheGroundUp() { _run.Assert("new"); _run.Assert("new.undo"); }

    [Fact] public void DesignsAreSavedWithTheMap() { _run.Assert("save"); _run.Assert("close"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.Equal(0, _run.ExitCode);
}

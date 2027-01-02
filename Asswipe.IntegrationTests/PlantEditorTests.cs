using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class PlantEditorRun
{
    public readonly ScenarioRun Run = new("plant-editor", ScenarioRun.Timeout(4));
}

/// <summary>The Plant Editor in the game: every plant that comes with it, changing one, and saving it to put it down.</summary>
[Trait("Category", "Integration")]
public sealed class PlantEditorTests(PlantEditorRun fixture) : IClassFixture<PlantEditorRun>
{
    private readonly ScenarioRun _run = fixture.Run;

    [Fact] public void EveryKindHasAPlantToStartFrom() { _run.Assert("starters"); _run.Assert("new"); }

    [Fact] public void ASliderChangesThePlant() { _run.Assert("slider"); _run.Assert("undo"); _run.Assert("seed"); _run.Assert("color"); }

    [Fact] public void AModelCanBeTheLeaf() => _run.Assert("own-leaf");

    [Fact] public void ASavedPlantStandsInTheGame() { _run.Assert("save"); _run.Assert("save.taken"); _run.Assert("solid"); _run.Assert("solid.gone"); _run.Assert("drawn"); }

    [Fact] public void EveryPlantGrowsInABiome() => _run.Assert("biome");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.Equal(0, _run.ExitCode);
}

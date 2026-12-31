using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Options > Graphics in the running game.</summary>
public sealed class GraphicsMenuTests(GraphicsMenuRun fixture) : IClassFixture<GraphicsMenuRun>
{
    [Fact] public void TheOptionsMenuOpensIt() => fixture.Run.Assert("opens");
    [Fact] public void EveryEffectHasASwitchThatWorks() => fixture.Run.Assert("switches");
    [Fact] public void LightBendsAndBouncesCanBeSet() => fixture.Run.Assert("limits");
    [Fact] public void ChoicesAreSaved() => fixture.Run.Assert("saved");
}

public sealed class GraphicsMenuRun
{
    public readonly ScenarioRun Run = new("graphics-menu", ScenarioRun.Timeout(3));
}

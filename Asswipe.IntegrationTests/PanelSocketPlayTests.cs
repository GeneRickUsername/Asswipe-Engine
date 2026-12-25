using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the panel socket scenario once for its tests.</summary>
public sealed class PanelSocketRun
{
    public readonly ScenarioRun Run = new("panel-sockets", ScenarioRun.Timeout(6));
}

/// <summary>A wiring panel put into a machine's side with the mouse, in the running game.</summary>
public sealed class PanelSocketPlayTests(PanelSocketRun fixture) : IClassFixture<PanelSocketRun>
{
    [Fact] public void AMountGoesIntoTheSocketPointedAt() { fixture.Run.Assert("load"); fixture.Run.Assert("mounts"); }

    [Fact] public void AltClickWalksUpToThePanelThere() => fixture.Run.Assert("arrives");
}

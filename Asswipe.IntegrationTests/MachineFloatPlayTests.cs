using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the scenario of a machine without gravity once for its tests.</summary>
public sealed class MachineFloatRun
{
    public readonly ScenarioRun Run = new("machine-float", ScenarioRun.Timeout(6));
}

/// <summary>Alt-click on a machine and on its board while floating upside down, in the running game.</summary>
public sealed class MachineFloatPlayTests(MachineFloatRun fixture) : IClassFixture<MachineFloatRun>
{
    [Fact] public void UpsideDownItTurnsUprightAtTheControls() { fixture.Run.Assert("load"); fixture.Run.Assert("controls"); }

    [Fact] public void AHitDoesNotTakeItAway() => fixture.Run.Assert("hit");

    [Fact] public void TooFarAwayItLetsGo() => fixture.Run.Assert("too-far");

    [Fact] public void TheBoardWorksTheSame() => fixture.Run.Assert("board");
}

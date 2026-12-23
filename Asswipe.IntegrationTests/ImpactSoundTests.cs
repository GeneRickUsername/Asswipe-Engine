using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the impact sound scenario once for all the impact sound tests.</summary>
public sealed class ImpactSoundRun
{
    public readonly ScenarioRun Run = new("impact-sounds", ScenarioRun.Timeout(8));
}

/// <summary>Whatever part of a body touches something is heard, in the real game (Arena).</summary>
[Trait("Category", "Integration")]
public sealed class ImpactSoundTests : IClassFixture<ImpactSoundRun>
{
    private readonly ScenarioRun _run;
    public ImpactSoundTests(ImpactSoundRun fixture) => _run = fixture.Run;

    [Fact] public void RunningOnAWallMakesSteps() { _run.Assert("wall.found"); _run.Assert("wallrun.steps"); }

    [Fact] public void ARollThudsOnTheFloor() => _run.Assert("roll.contacts");

    [Fact] public void ALimpBodyIsHeardBelowTheDamageThreshold() => _run.Assert("ragdoll.contacts");
}

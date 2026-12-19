using System.Diagnostics;
using Xunit;
using var process = new Process { StartInfo = info };

namespace Asswipe.IntegrationTests;

public sealed class WoundTests : IClassFixture<WoundRun>
{
    private readonly ScenarioRun _run;
    public WoundTests(WoundRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void PressingWinsOverCombatArms() { _run.Assert("press.in-fight"); _run.Assert("press.owns-arms"); _run.Assert("press.holds-wound"); }

    [Fact] public void PressingTucksTheHurtArm() => _run.Assert("press.tucks-arm");

    [Fact] public void LettingGoGivesTheArmsBack() => _run.Assert("press.lets-go");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}


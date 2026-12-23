using System.Diagnostics;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class WoundTests : IClassFixture<WoundRun>
{
    private readonly ScenarioRun _run;
    public WoundTests(WoundRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void PressingWinsOverCombatArms() { _run.Assert("press.in-fight"); _run.Assert("press.owns-arms"); _run.Assert("press.holds-wound"); }

    [Fact] public void PressingTucksTheHurtArm() => _run.Assert("press.tucks-arm");

    [Fact] public void LettingGoGivesTheArmsBack() => _run.Assert("press.lets-go");

    [Fact] public void WoundsStayUntilTheyHeal() { _run.Assert("wounds.of-blows"); _run.Assert("wounds.clotted"); _run.Assert("wounds.reopen"); }

    [Fact] public void WoundsAreTreatedByHand() { _run.Assert("surgery.close"); _run.Assert("surgery.organ"); }

    [Fact] public void PartsCanBeSwapped() { _run.Assert("parts.arm"); _run.Assert("parts.organ"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}


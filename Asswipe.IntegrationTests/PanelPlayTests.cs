using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The character panel in the running game.</summary>
public sealed class PanelPlayTests(PanelRun fixture) : IClassFixture<PanelRun>
{
    private readonly ScenarioRun _run = fixture.Run;

    [Fact] public void ItsKeyOpensAndClosesIt() { _run.Assert("load"); _run.Assert("open"); _run.Assert("close"); }

    [Fact] public void ItFollowsTheNumbersAndExplainsThem() { _run.Assert("follows"); _run.Assert("explains"); }
}

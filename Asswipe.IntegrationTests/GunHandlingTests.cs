using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The player's guns, from the holster to the last round.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class GunHandlingTests(GunHandlingRun fixture) : IClassFixture<GunHandlingRun>
{
    private readonly ScenarioRun _run = fixture.Run;

    [Fact] public void TheKitCarriesAllThree() { _run.Assert("arena"); _run.Assert("kit"); }

    [Theory]
    [InlineData("M1911", "RackSlide")]
    [InlineData("AR15", "RackSlide")]
    [InlineData("ColtPython", null)]
    public void EachIsDrawnHandledAndFired(string id, string? rack)
    {
        _run.Assert($"{id}.drawn");
        _run.Assert($"{id}.held");
        if (rack != null) _run.Assert($"{id}.{rack}");
        _run.Assert($"{id}.EjectMagazine");
        _run.Assert($"{id}.InsertMagazine");
        _run.Assert($"{id}.fires");
        _run.Assert($"{id}.stowed");
    }
}

using Asswipe.Client.Graphics;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Glass in the running game: what is seen through it, and the light that gets through.</summary>
public sealed class GlassTests(GlassRun fixture) : IClassFixture<GlassRun>
{
    [Fact] public void TheBoardAndItsSpotAreInSight() => fixture.Run.Assert("scene");
    [Fact] public void TheSecondUvPicksTheSlot() => fixture.Run.Assert("slots");
    [Fact] public void APaneColoursWhatIsBehindIt() => fixture.Run.Assert("tint");
    [Fact] public void AScreenIsSeenThroughItsGlass() => fixture.Run.Assert("screen");
    [Fact] public void APieceOfGlassBendsLightOnce() => fixture.Run.Assert("bend");
    [Fact] public void ARayGetsThroughOnlySoManyPieces() => fixture.Run.Assert("passes");
    [Fact] public void LampsShineThroughItInItsColour() => fixture.Run.Assert("light");
    [Fact] public void LightBouncesAsOftenAsItMay() => fixture.Run.Assert("bounces");
}

public sealed class GlassRun
{
    public readonly ScenarioRun Run = new("glass", ScenarioRun.Timeout(4));
}

public sealed class GraphicsLimitTests
{
    [Fact]
    public void EachPressGoesOneFurtherAndThenBackToTheLeast()
    {
        var settings = new GraphicsSettings();
        foreach (var limit in GraphicsSettings.Limits)
        {
            int first = limit.Get(settings);
            var met = new HashSet<int>();
            for (int i = limit.Least; i <= limit.Most; i++) { met.Add(limit.Get(settings)); limit.Next(settings); }
            Assert.Equal(limit.Most - limit.Least + 1, met.Count);
            Assert.Equal(first, limit.Get(settings));
            limit.Set(settings, 1000);
            Assert.Equal(limit.Most, limit.Get(settings));
        }
    }
}

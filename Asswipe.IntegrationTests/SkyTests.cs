using System.Numerics;
using Asswipe.Shared.Data.Space;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The sky shows what is really up there.</summary>
public sealed class SkyTests : IClassFixture<SkyRun>
{
    private const float Sun = 0.00465f;
    private readonly ScenarioRun _run;

    public SkyTests(SkyRun fixture) => _run = fixture.Run;

    [Theory]
    [InlineData(0f, 0.0045f, 0.063f)] // a ring of sun is left
    [InlineData(0f, 0.01f, 0f)] // all of it gone
    [InlineData(0.02f, 0.01f, 1f)] // beside it
    [InlineData(0.00465f, 0.00465f, 0.5f)] // half way in
    public void SomethingInFrontOfTheSunHidesIt(float apart, float size, float shows)
    {
        var toward = Vector3.Normalize(new Vector3(MathF.Tan(apart), 0f, 1f));
        Assert.Equal(shows, SkySight.Unblocked(Vector3.UnitZ, Sun, toward * 384f, 384f * MathF.Sin(size)), 0.02f);
        Assert.Equal(1f, SkySight.Unblocked(-Vector3.UnitZ, Sun, toward * 384f, 384f * MathF.Sin(size)));
    }

    [Fact] public void TheMoonIsWhereItShouldBeByNight() { _run.Assert("load"); _run.Assert("night.moon-in-view"); _run.Assert("night.light"); _run.Assert("night.moon"); }

    [Fact] public void AndByDay() { _run.Assert("day.moon-in-view"); _run.Assert("day.light"); _run.Assert("day.moon"); }

    [Fact] public void StarsOnlyShowAtNight() { _run.Assert("night.stars"); _run.Assert("day.stars"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

/// <summary>Looking at the sun.</summary>
public sealed class SunTests(SunRun fixture) : IClassFixture<SunRun>
{
    [Fact] public void ItGlowsFarBeyondItsDisc() => fixture.Run.Assert("glow");
}

public sealed class SunRun
{
    public readonly ScenarioRun Run = new("sun", ScenarioRun.Timeout(3));
}

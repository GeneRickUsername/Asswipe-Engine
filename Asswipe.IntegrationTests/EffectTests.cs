using Asswipe.Client.Systems.Effects;
using Asswipe.Shared.Prototypes.Graphics;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What happens to the lit picture on its way to the screen, in the running game.</summary>
public sealed class EffectTests(EffectRun fixture) : IClassFixture<EffectRun>
{
    [Fact] public void EveryStepDraws() => fixture.Run.Assert("draws");
    [Fact] public void ShinySurfacesMirrorWhatRaysHit() => fixture.Run.Assert("mirrors");
    [Fact] public void TheLensHasSomeDirt() => fixture.Run.Assert("dirt");
    [Fact] public void OnlyWhatIsOutOfFocusIsSoft() => fixture.Run.Assert("focus");
    [Fact] public void HotAirBendsWhatIsBehindIt() => fixture.Run.Assert("heat");
    [Fact] public void GlowingThingsAreBrightAndThatSpreads() => fixture.Run.Assert("glow");
    [Fact] public void EverythingCanBeSwitchedOff() => fixture.Run.Assert("off");

    [Fact]
    public void AimingNarrowsWhatIsSharp()
    {
        var rules = new PictureEffectsPrototype();
        var (at, aiming) = (CameraFocusSystem.Of(rules, 10f, 0f), CameraFocusSystem.Of(rules, 10f, 1f));
        Assert.True(at.X < 10f && at.Y > 10f);
        Assert.Equal(0f, at.W); // nothing in front is soft, such as the player
        Assert.True(aiming.Z > at.Z && aiming.W > 0f);
    }
}

public sealed class EffectRun
{
    public readonly ScenarioRun Run = new("effects", ScenarioRun.Timeout(4));
}

/// <summary>What the lens makes of lights.</summary>
public sealed class GlareTests(GlareRun fixture) : IClassFixture<GlareRun>
{
    [Fact] public void ALampHasAGlowAndAStreak() => fixture.Run.Assert("shines");
    [Fact] public void NotFromBehindSomething() => fixture.Run.Assert("hidden");
}

public sealed class GlareRun
{
    public readonly ScenarioRun Run = new("glare", ScenarioRun.Timeout(3));
}

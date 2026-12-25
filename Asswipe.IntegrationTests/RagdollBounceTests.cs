using Asswipe.Shared.Physics;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Bodies thrown at the ground in the real game: hard hits bounce, soft ones settle.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class RagdollBounceTests(RagdollBounceRun fixture) : IClassFixture<RagdollBounceRun>
{
    [Fact] public void ASoftDropSettles() { fixture.Run.Assert("load"); fixture.Run.Assert("soft"); }
    [Fact] public void ALimpBodyBounces() => fixture.Run.Assert("limp");
    [Fact] public void AFlailingBodyBounces() => fixture.Run.Assert("flail");
    [Fact] public void AVeryFastBodyBouncesAndStaysOnTheGround() => fixture.Run.Assert("fast");
    [Fact] public void AnAirRollIntoTheGroundBounces() => fixture.Run.Assert("air-roll");
}

public sealed class SurfaceReboundTests
{
    [Fact]
    public void SoftHitsGiveNothingBackAndHardOnesNeverMoreThanAShare()
    {
        Assert.Equal(0f, SurfaceRebound.Speed(-5f));
        Assert.Equal(0f, SurfaceRebound.Speed(SurfaceRebound.SoftSpeed));
        Assert.Equal(SurfaceRebound.HardSpeed * SurfaceRebound.Share, SurfaceRebound.Speed(SurfaceRebound.HardSpeed), 4);
        float last = 0f;
        for (float into = 0f; into < 30f; into += 0.25f)
        {
            float back = SurfaceRebound.Speed(into);
            Assert.True(back >= last && back <= into * SurfaceRebound.Share + 1e-4f);
            last = back;
        }
    }
}

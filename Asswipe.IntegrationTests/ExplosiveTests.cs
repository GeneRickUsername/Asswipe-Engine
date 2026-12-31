using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class ExplosiveTests
{
    [Fact]
    public void TntCubeRootScalingMatchesHopkinsonCranz()
    {
        // 8x TNT yield -> exactly 2x blast radius and same overpressure at 2x distance!
        float r1 = TntBlastModel.BlastRadius(1.0f);
        float r8 = TntBlastModel.BlastRadius(8.0f);
        Assert.Equal(r1 * 2f, r8, 3);

        float p1 = TntBlastModel.OverpressureKpa(1.0f, 3.0f);
        float p8 = TntBlastModel.OverpressureKpa(8.0f, 6.0f);
        Assert.Equal(p1, p8, 2);

        // Overpressure falls off monotonically with distance
        Assert.True(TntBlastModel.OverpressureKpa(0.25f, 1f) > TntBlastModel.OverpressureKpa(0.25f, 3f));
        Assert.True(TntBlastModel.BlastDamage(TntBlastModel.OverpressureKpa(0.25f, 1f)) > 0f);
        Assert.Equal(0f, TntBlastModel.BlastDamage(5f)); // below 10 kPa cutoff
    }

    [Fact]
    public void ExplosiveComponentSupportsTimerPenetrationAndBothTriggers()
    {
        var timer = new ExplosiveComponent { TntKg = 0.06f, Trigger = DetonationTrigger.Timer, TimerSeconds = 3.5f, Armed = true };
        var pen = new ExplosiveComponent { TntKg = 0.25f, Trigger = DetonationTrigger.Penetration, PenetrationLimitMeters = 0.15f };
        var aphe = new ExplosiveComponent { TntKg = 0.4f, Trigger = DetonationTrigger.Both, FuseOnPenetration = true, TimerSeconds = 0.015f, PenetrationLimitMeters = 0.35f };

        Assert.True((timer.Trigger & DetonationTrigger.Timer) != 0);
        Assert.True((pen.Trigger & DetonationTrigger.Penetration) != 0);
        Assert.True((aphe.Trigger & DetonationTrigger.Both) == DetonationTrigger.Both);
        Assert.True(aphe.FuseOnPenetration);
        Assert.True(TntBlastModel.ImpulseNs(1.0f, 2.0f) > TntBlastModel.ImpulseNs(0.06f, 2.0f));
    }
}

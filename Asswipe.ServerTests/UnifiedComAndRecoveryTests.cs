using System.Numerics;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Movement;
using Asswipe.Shared.Physics;
using Xunit;

namespace Asswipe.ServerTests;

public sealed class UnifiedComAndRecoveryTests
{
    [Fact]
    public void PostureHeightEstimate_AdaptsToStandingCrouchRollAndCrawl()
    {
        var standing = new CombatMovementComponent { Mode = MovementMode.Free, Crouch = 0f };
        var crouched = new CombatMovementComponent { Mode = MovementMode.Free, Crouch = 1f };
        var rolling = new CombatMovementComponent { Mode = MovementMode.Free, Maneuver = Maneuver.Roll, RollRadius = 0.44f };
        var crawling = new CombatMovementComponent { Mode = MovementMode.Crawl };

        float hStand = BodyCenterOfMass.PostureHeightEstimate(in standing, 0.95f);
        float hCrouch = BodyCenterOfMass.PostureHeightEstimate(in crouched, 0.95f);
        float hRoll = BodyCenterOfMass.PostureHeightEstimate(in rolling, 0.95f);
        float hCrawl = BodyCenterOfMass.PostureHeightEstimate(in crawling, 0.95f);

        Assert.Equal(0.95f, hStand, 3);
        Assert.True(hCrouch < hStand * 0.72f);
        Assert.Equal(0.44f, hRoll, 3);
        Assert.True(hCrawl < hRoll);
    }

    [Fact]
    public void StandingBalance_ScalesPendulumTipRateWithLiveLocalGravity()
    {
        var feet = new[] { new Vector3(-0.12f, 0f, 0f), new Vector3(0.12f, 0f, 0f) };
        var stance = new Stance(Vector3.Zero, 1.0f, 1f, 1f, 0f);
        var tuning = new BalanceTuning();

        var moon = new StandingBalance();
        var earth = new StandingBalance();
        var heavy = new StandingBalance();

        moon.Step(in tuning, in stance, feet, Vector3.UnitY, 0.016f, gravity: 1.62f);
        earth.Step(in tuning, in stance, feet, Vector3.UnitY, 0.016f, gravity: 9.81f);
        heavy.Step(in tuning, in stance, feet, Vector3.UnitY, 0.016f, gravity: 24.79f);

        Assert.True(moon.Tips < earth.Tips && earth.Tips < heavy.Tips,
            $"Expected moon.Tips ({moon.Tips:F2}) < earth.Tips ({earth.Tips:F2}) < heavy.Tips ({heavy.Tips:F2}).");
        Assert.InRange(BodyCenterOfMass.GravityVelocityScale(9.81f), 0.999f, 1.001f);
        Assert.True(BodyCenterOfMass.GravityVelocityScale(1.62f) < 0.5f);
        Assert.True(BodyCenterOfMass.GravityVelocityScale(24.79f) > 1.5f);
    }
}

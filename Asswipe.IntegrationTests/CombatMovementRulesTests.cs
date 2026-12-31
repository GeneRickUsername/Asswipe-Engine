using System.Numerics;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Movement;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The leap's speed curve and the combat no-tilt switch: pure movement rules, no game needed.</summary>
public sealed class CombatMovementRulesTests
{
    [Fact]
    public void LeapCoversItsDistanceAndEasesToAStop()
    {
        const float distance = 1.8f, length = 0.45f, dt = 0.001f;
        float travelled = 0f, last = float.MaxValue;
        for (float t = 0f; t < length; t += dt)
        {
            float v = MovementManeuvers.LeapSpeed(distance, length, t);
            Assert.True(v <= last + 1e-4f);
            last = v;
            travelled += v * dt;
        }
        Assert.InRange(travelled, distance * 0.99f, distance * 1.01f);
        Assert.Equal(0f, MovementManeuvers.LeapSpeed(distance, length, length));
    }

    private static float TiltAfterBraking(bool inCombat)
    {
        var move = new CombatMovementComponent { Gravity = 18f, MaxTilt = 35f, TiltFrequency = 2.4f, TiltDamping = 0.6f, Grounded = true, InCombat = inCombat };
        // Running at 5 m/s, then stopping hard over a few frames: a big deceleration.
        move.LastGroundVelocity = new Vector3(0f, 0f, 5f);
        float worst = 0f;
        for (int i = 0; i < 20; i++)
        {
            CombatMovementSystem.StepFacingAndTilt(ref move, i < 3 ? new Vector3(0f, 0f, 1f) : Vector3.Zero, Vector3.UnitY, 1f / 60f);
            worst = MathF.Max(worst, move.Tilt.Length());
        }
        return worst;
    }

    [Fact]
    public void BodyLeansIntoItsMovesOutsideAFightButNotInOne()
    {
        Assert.True(TiltAfterBraking(false) > 1f);
        Assert.True(TiltAfterBraking(true) < 0.01f);
    }

    [Fact]
    public void SweepForgetsTargetsItLeavesSoItCanHitThemAgain()
    {
        var hit = new List<int> { 1, 2, 3 };
        Asswipe.Client.Systems.Combat.CombatActionSystem.ForgetUntouched(hit, new HashSet<int> { 2 });
        Assert.Equal(new[] { 2 }, hit);
        Asswipe.Client.Systems.Combat.CombatActionSystem.ForgetUntouched(hit, new HashSet<int>());
        Assert.Empty(hit);
    }
}

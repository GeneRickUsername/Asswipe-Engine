using System.Numerics;
using Asswipe.Shared.Data.Movement;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Balance over any number of feet: two are as they always were, and one, three and six hold a body up too.</summary>
public sealed class StandingBalanceTests
{
    private const float Dt = 1f / 60f;

    /// <summary>Feet in a ring round the body, the first one ahead of it. One foot is right under it.</summary>
    private static List<Vector3> Feet(int count, float apart = 0.3f) => count == 1 ? [Vector3.Zero]
        : Enumerable.Range(0, count).Select(i => new Vector3(MathF.Sin(MathF.Tau * i / count), 0f, MathF.Cos(MathF.Tau * i / count)) * apart).ToList();

    /// <summary>Pushes a body and gives it some seconds. Returns how it ended and how many steps it took.</summary>
    private static (bool Fell, int Steps, float Off) Push(List<Vector3> feet, Vector3 push, float legs = 1f)
    {
        var balance = new StandingBalance { Velocity = push };
        int steps = 0;
        for (float t = 0; t < 3f; t += Dt)
        {
            int before = balance.Steps;
            if (balance.Step(new BalanceTuning(), new Stance(Vector3.Zero, 1f, legs, 1f, 0f), feet, Vector3.UnitY, Dt) == BalanceOutcome.Falls) return (true, steps, balance.Offset.Length());
            if (balance.Steps > before) steps++;
        }
        return (false, steps, balance.Offset.Length());
    }

    [Theory]
    [InlineData(1, 0.65f)]
    [InlineData(2, 1f)]
    [InlineData(3, 1f)]
    [InlineData(6, 1f)]
    public void ABodyStaysUpAfterAPush(int feet, float legs)
    {
        foreach (var way in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, new Vector3(-0.7f, 0f, -0.7f) })
        {
            var (fell, _, off) = Push(Feet(feet), way * 1.2f, legs);
            Assert.False(fell);
            Assert.InRange(off, 0f, 0.01f);
        }
    }

    /// <summary>The same sums as the balance had when it only knew two feet: every step has to come out the same.</summary>
    [Fact]
    public void TwoFeetBalanceExactlyAsBefore()
    {
        Vector3 up = Vector3.UnitY, center = new(0.05f, 0f, 0.02f), a = new(-0.15f, 0f, 0.1f), b = new(0.2f, 0f, -0.08f);
        const float height = 0.95f, legs = 0.8f, gain = 0.9f, buckle = 0.1f, g = 9.81f, radius = 0.12f;
        static float ToLine(Vector3 p, Vector3 from, Vector3 to)
        {
            Vector3 along = to - from;
            return Vector3.Distance(p, from + along * Math.Clamp(Vector3.Dot(p - from, along) / along.LengthSquared(), 0f, 1f));
        }
        foreach (var push in new[] { new Vector3(0.6f, 0f, 0.1f), new Vector3(0.9f, 0f, -1.1f), new Vector3(-1.6f, 0f, 1.2f), new Vector3(2.4f, 0f, 2f) })
        {
            var now = new StandingBalance { Velocity = push };
            Vector3 offset = Vector3.Zero, velocity = push;
            float stepLeft = 0f, calm = 0f;
            int steps = 0;
            for (int i = 0; i < 240; i++)
            {
                float stiffness = 40f * (0.25f + 0.75f * legs) * (0.3f + 0.7f * gain) * (1f - 0.6f * buckle);
                velocity += (offset * (g / height - stiffness) - velocity * 9f) * Dt;
                offset += velocity * Dt;
                Vector3 capture = center + offset + velocity / MathF.Sqrt(g / height);
                float outside = MathF.Max(0f, ToLine(capture, a, b) - radius - MathF.Max(0f, ToLine(center, a, b) - radius));
                float reach = 0.6f * (0.35f + 0.65f * legs) * (0.5f + 0.5f * gain);
                bool fell = false, stepping = false;
                if (stepLeft > 0f)
                {
                    stepLeft -= Dt;
                    float absorb = MathF.Min(1f, Dt / 0.24f * 1.6f);
                    offset *= 1f - absorb;
                    velocity *= 1f - absorb * 0.85f;
                    stepping = stepLeft > 0f;
                }
                else if (outside > 0.02f)
                {
                    fell = (capture - center).Length() > reach * 1.6f || steps >= 3 || offset.Length() > 0.45f;
                    if (!fell) { stepLeft = 0.24f; steps++; stepping = true; }
                }
                var outcome = now.Step(new BalanceTuning(), new Stance(center, height, legs, gain, buckle), [a, b], up, Dt);
                Assert.Equal(fell ? BalanceOutcome.Falls : stepping ? BalanceOutcome.Steps : BalanceOutcome.Holds, outcome);
                if (fell) break;
                calm = offset.LengthSquared() < 1e-4f && velocity.LengthSquared() < 0.01f ? calm + Dt : 0f;
                if (calm > 0.4f) steps = 0;
                Assert.Equal(steps, now.Steps);
                Assert.True(Vector3.Distance(offset, now.Offset) < 1e-4f && Vector3.Distance(velocity, now.Velocity) < 1e-3f && MathF.Abs(outside - now.Outside) < 1e-4f);
            }
        }
    }

    [Fact]
    public void MoreFeetStepLess()
    {
        int one = Push(Feet(1), Vector3.UnitX * 1.2f).Steps, two = Push(Feet(2), Vector3.UnitX * 1.2f).Steps, six = Push(Feet(6), Vector3.UnitX * 1.2f).Steps;
        Assert.True(one > 0 && two > 0);
        Assert.Equal(0, six);
    }

    [Fact]
    public void AHardShoveStillFellsThemAll()
    {
        foreach (int feet in new[] { 1, 2, 3, 6 }) Assert.True(Push(Feet(feet), Vector3.UnitX * 6f).Fell);
    }

    [Fact]
    public void WithoutFeetItFalls() => Assert.True(Push([], Vector3.UnitX * 0.5f).Fell);

    [Fact]
    public void TwoFeetAreTheLineBetweenThem()
    {
        List<Vector2> feet = [new(-0.2f, 0f), new(0.2f, 0f)];
        Assert.Equal(0f, FootSupport.Outside(new(0.1f, 0f), feet), 1e-5f);
        Assert.Equal(0.3f, FootSupport.Outside(new(0.1f, 0.3f), feet), 1e-5f);
        Assert.Equal(0.5f, FootSupport.Outside(new(0.5f, -0.4f), feet), 1e-5f);
    }

    [Fact]
    public void ManyFeetAreTheAreaAroundThem()
    {
        List<Vector2> feet = [new(0, 0), new(2, 0), new(1, 0.5f), new(2, 2), new(0, 2), new(1, 0)];
        Assert.Equal(4, FootSupport.Around(feet).Count);
        Assert.Equal(0f, FootSupport.Outside(new(1, 1), feet));
        Assert.Equal(1f, FootSupport.Outside(new(3, 1), feet), 1e-5f);
        Assert.True(FootSupport.CanLift(new(0.5f, 1.5f), feet, 1, 0f));
        Assert.False(FootSupport.CanLift(new(1.8f, 0.1f), [new(0, 0), new(2, 0), new(2, 2), new(0, 2)], 1, 0.1f));
    }

    [Fact]
    public void OneGoodLegCarriesMostOfIt()
    {
        Assert.Equal(1f, StandingBalance.Strength([1f, 1f]), 1e-5f);
        Assert.Equal(0.685f, StandingBalance.Strength([0.1f, 1f]), 1e-5f);
        Assert.Equal(0.65f, StandingBalance.Strength([1f, 0f]), 1e-5f);
        Assert.Equal(1f, StandingBalance.Strength([1f]), 1e-5f);
        Assert.Equal(0.93f, StandingBalance.Strength([1f, 1f, 1f, 1f, 1f, 0f]), 1e-5f);
    }
}

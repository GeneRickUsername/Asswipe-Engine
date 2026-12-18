using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Bind and bounce rules plus hit-shape parsing: pure rules, no game needed.</summary>
public sealed class BindRulesTests
{
    [Fact]
    public void LeverageIsStrongestAtTheHand()
    {
        Assert.True(BindRules.Leverage(0f) > BindRules.Leverage(0.5f));
        Assert.True(BindRules.Leverage(0.5f) > BindRules.Leverage(1f));
        Assert.Equal(1f, BindRules.Leverage(-3f));
        Assert.Equal(0.3f, BindRules.Leverage(9f), 3);
    }

    [Fact]
    public void BindChanceLeansOnTimingStrengthAndPlace()
    {
        float even = BindRules.BindChance(0f, 1f, 0.5f);
        Assert.Equal(0.5f, even, 3);
        Assert.True(BindRules.BindChance(1f, 1f, 0.5f) > even);
        Assert.True(BindRules.BindChance(0f, 2f, 0.5f) > even);
        Assert.True(BindRules.BindChance(0f, 1f, 0f) > BindRules.BindChance(0f, 1f, 1f));
        Assert.InRange(BindRules.BindChance(1f, 4f, 0f), 0.1f, 0.9f);
        Assert.InRange(BindRules.BindChance(-1f, 0.25f, 1f), 0.1f, 0.9f);
    }

    [Fact]
    public void BindsFollowsItsChance()
    {
        var random = new SharedRandom(77u);
        int binds = 0;
        for (int i = 0; i < 4000; i++) if (BindRules.Binds(ref random, 0f, 1f, 0.5f)) binds++;
        Assert.InRange(binds, 1800, 2200);
    }

    [Fact]
    public void HeavierWeaponsBounceLess()
    {
        Assert.True(BindRules.BounceDistance(10f, 1f) > BindRules.BounceDistance(10f, 4f));
        Assert.Equal(3f, BindRules.BounceDistance(1000f, 1f));
    }

    [Fact]
    public void ContestTurnsTowardTheStrongerAndEndsInADisarm()
    {
        float a = BindRules.Push(1500f, 0.2f), b = BindRules.Push(1500f, 0.9f);
        Assert.True(BindRules.AxleStep(a, true, b, true, 1f) > 0f); // a has the contact nearer their hand
        Assert.Equal(0f, BindRules.AxleStep(a, false, b, false, 1f));
        Assert.Equal(BindEnd.Holding, BindRules.EndOf(BindRules.AxleLimit, false));
        Assert.Equal(BindEnd.Disarm, BindRules.EndOf(-BindRules.AxleLimit, true));
        Assert.Equal(BindEnd.Holding, BindRules.EndOf(0.1f, true));
    }

    [Fact]
    public void SteppingInSlidesTheContactTowardTheHand()
    {
        Assert.True(BindRules.Slide(0.6f, 1f, 0.5f) < 0.6f);
        Assert.True(BindRules.Slide(0.6f, -1f, 0.5f) > 0.6f);
        Assert.Equal(0f, BindRules.Slide(0.1f, 1f, 5f));
    }

    [Fact]
    public void HitShapeIsAPointWithoutAnEnd()
    {
        Assert.True(new WeaponHitShape { From = "Pommel" }.IsPoint);
        Assert.False(new WeaponHitShape { From = "Grip", To = "Edge" }.IsPoint);
    }

    [Fact]
    public void BindLocationIsTwoDistancesThatAddUpToTheSeparation()
    {
        var (a0, d0) = BindRules.Location(2f, 0f);
        Assert.Equal(1f, a0, 3); Assert.Equal(1f, d0, 3);
        var (a1, d1) = BindRules.Location(2f, BindRules.AxleLimit);
        Assert.True(a1 > a0 && d1 < d0 && Math.Abs(a1 + d1 - 2f) < 1e-4f, "the attacker ahead pushes the bind toward the defender");
        var (a2, d2) = BindRules.Location(2f, -BindRules.AxleLimit);
        Assert.True(a2 < a0 && d2 > d0 && Math.Abs(a2 + d2 - 2f) < 1e-4f);
        Assert.True(a1 <= 1.8f + 1e-4f && a2 >= 0.2f - 1e-4f, "never closer than a tenth to either body");
    }

    [Fact]
    public void BindPointIsMovedOntoTheBlade()
    {
        var on = BindRules.ClosestOnSegment(new(0, 0, 0), new(0, 0, 1), new(0.3f, 0.2f, 0.5f));
        Assert.Equal(0f, on.X, 4); Assert.Equal(0.5f, on.Z, 4);
        Assert.Equal(1f, BindRules.ClosestOnSegment(new(0, 0, 0), new(0, 0, 1), new(0f, 0f, 5f)).Z, 4);
        Assert.Equal(0f, BindRules.ClosestOnSegment(new(0, 0, 0), new(0, 0, 1), new(0f, 0f, -5f)).Z, 4);
    }

    [Fact]
    public void FullParryBindsHalfTheTime()
    {
        var random = new SharedRandom { Seed = 12345u };
        int binds = 0;
        for (int i = 0; i < 4000; i++) if (BindRules.Rolls(ref random)) binds++;
        Assert.InRange(binds, 1800, 2200);
    }
}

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
}

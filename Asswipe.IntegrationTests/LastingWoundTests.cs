using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Prototypes.Body;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Wounds that last: a limb is as hurt as they are, and each heals its own way.</summary>
public sealed class LastingWoundTests
{
    private static readonly WoundHealingPrototype Rules = new();
    private static readonly WoundPrototype Cut = new() { ID = "Cut", Name = "cut", From = WoundKind.Hacking, Open = true, DepthPerDamage = 0.0015f, Dirt = 0.05f };
    private static readonly WoundPrototype Hole = new() { ID = "Hole", Name = "hole", From = WoundKind.Piercing, Open = true, DepthPerDamage = 0.004f, HealsAbove = 0.03f };
    private static readonly WoundPrototype Bruise = new() { ID = "Bruise", Name = "bruise", From = WoundKind.Crushing };
    private static readonly WoundPrototype Broken = new() { ID = "Broken", Name = "broken bone", From = WoundKind.Crushing, AtLeast = 25f, Bones = ["forearm"], Heals = false };

    private static void Pass(WoundList list, float seconds)
    {
        for (float t = 0f; t < seconds; t += 0.5f) list.Heal(0.5f, 0.15f);
    }

    [Fact]
    public void ALimbIsAsHurtAsItsWoundsAndAClottedOneIsStillThere()
    {
        var list = new WoundList(Rules);
        var cut = list.Add(Cut, "forearm.L", Limb.ArmL, 12f);
        cut.BleedId = 3;
        list.Add(Bruise, "hand.L", Limb.ArmL, 8f);
        list.Add(Bruise, "chest", null, 5f);
        Assert.Equal(20f, list.Damage(Limb.ArmL), 1e-4f);
        Assert.Equal(5f, list.Damage(null), 1e-4f);
        Assert.Equal(WoundState.Open, cut.State);
        cut.BleedId = -1;
        Assert.Equal(WoundState.Clotted, cut.State);
        Assert.Contains(cut, list.All);
        Assert.Equal(20f, list.Damage(Limb.ArmL), 1e-4f);
    }

    [Theory]
    [InlineData(true, 400f)]
    [InlineData(false, 800f)]
    public void AClosedWoundHealsInSevenMinutesAndAClottedOneInTwiceThat(bool shut, float seconds)
    {
        var list = new WoundList(Rules);
        list.Add(Cut, "shin.R", Limb.LegR, 60f).Shut = shut;
        Pass(list, seconds - 20f);
        Assert.NotEmpty(list.All);
        Pass(list, 40f);
        Assert.Empty(list.All);
        Assert.Equal(shut ? 0 : 1, list.Scars.Count);
    }

    [Fact]
    public void SomeNeedHelp()
    {
        var list = new WoundList(Rules);
        var broken = list.Add(Broken, "forearm.R", Limb.ArmR, 5f);
        var deep = list.Add(Hole, "hand.R", Limb.ArmR, 10f);
        var shallow = list.Add(Hole, "hand.R", Limb.ArmR, 5f);
        var stuck = list.Add(Hole, "hand.R", Limb.ArmR, 5f);
        stuck.Stuck.Add("bullet");
        Pass(list, 120f);
        Assert.Equal([broken, deep, stuck], list.All);
        Assert.Equal(20f, list.Damage(Limb.ArmR), 1e-4f);
        deep.Shut = true;
        Assert.Equal(10f, list.Feed(Limb.ArmR, 50f), 1e-4f);
        Assert.Equal([broken, stuck], list.All);
    }

    [Fact]
    public void ABleedingWoundDoesNotHeal()
    {
        var list = new WoundList(Rules);
        list.Add(Cut, "hand.L", Limb.ArmL, 3f).BleedId = 1;
        Pass(list, 120f);
        Assert.Equal(3f, list.Damage(Limb.ArmL), 1e-4f);
    }

    [Fact]
    public void TooManyMergeWithoutLosingAny()
    {
        var list = new WoundList(Rules);
        list.Add(Cut, "hand.L", Limb.ArmL, 1f);
        for (int i = 0; i < 40; i++) list.Add(Bruise, i % 2 == 0 ? "shin.L" : "shin.R", i % 2 == 0 ? Limb.LegL : Limb.LegR, 1f + i);
        Assert.Equal(Rules.Most, list.All.Count);
        Assert.Contains(list.All, w => w.Type == Cut);
        Assert.Equal(1f + 40f + 780f, list.All.Sum(w => w.Damage), 1e-2f);
        Assert.Equal(20f + 380f, list.Damage(Limb.LegL), 1e-2f);
    }

    [Fact]
    public void ADirtyWoundPoisonsTheBloodAfterTenMinutesUnlessItIsCleaned()
    {
        var list = new WoundList(Rules);
        var cut = list.Add(Cut, "hand.L", Limb.ArmL, 10f);
        Assert.Equal(0f, list.Fester(3600f));
        cut.Dirt = 0.5f;
        Assert.Equal(0f, list.Fester(590f));
        Assert.True(list.Fester(20f) > 0f);
        Assert.Equal("Cut, left hand, clotted, infected", WoundWords.Of(cut, Rules));
        cut.Dirt = 0f;
        Assert.Equal(0f, list.Fester(20f));
        Assert.Equal(0f, cut.Foul);
    }

    [Theory]
    [InlineData("forearm.L", 30f, true)]
    [InlineData("forearm.L", 20f, false)]
    [InlineData("chest", 30f, false)]
    public void OnlyHardBlowsToTheRightBoneBreakIt(string bone, float damage, bool breaks) => Assert.Equal(breaks, Broken.Fits(WoundKind.Crushing, bone, damage));
}

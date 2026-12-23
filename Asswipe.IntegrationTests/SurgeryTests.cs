using Asswipe.Shared.Combat;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Building;
using Asswipe.Shared.Prototypes.Tools;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Surgery: the chances the design promises, which step fits a wound, and how well it heals after.</summary>
public sealed class SurgeryTests
{
    private static readonly WoundPrototype Cut = new() { ID = "Cut", Name = "cut", From = WoundKind.Hacking, Open = true, DepthPerDamage = 0.0015f };

    /// <summary>The design's example: an untrained hand putting back a shoulder, which asks for prying 3.</summary>
    [Theory]
    [InlineData(1, 51)]
    [InlineData(2, 41)]
    [InlineData(5, 11)]
    public void PuttingAShoulderBackHarmsAsOftenAsDesigned(int prying, int percent)
    {
        var fit = ToolFit.Of(new Dictionary<ToolRating, int> { [ToolRating.Prying] = prying }, new Dictionary<ToolRating, int> { [ToolRating.Prying] = 3 }, new ToolRulesPrototype());
        Assert.True(fit.Able);
        var rules = new WorkmanshipPrototype();
        Assert.Equal(percent, Enumerable.Range(1, 100).Count(roll => Workmanship.Of(40 + fit.Bonus, roll, 0, rules) == null));
    }

    [Fact]
    public void AStepFitsOnlyAWoundThatIsReadyForIt()
    {
        var widen = new SurgeryStepPrototype { Does = SurgeryDeed.Deeper, Wounds = ["Cut"], Layer = WoundLayer.None, Stuck = true };
        var sew = new SurgeryStepPrototype { Does = SurgeryDeed.Close, Wounds = ["Cut"], Bones = ["forearm"], Stuck = false };
        var wound = new Wound(Cut, "forearm.L", null);
        Assert.False(widen.Fits(wound));
        Assert.True(sew.Fits(wound));
        wound.Stuck.Add("bullet");
        Assert.True(widen.Fits(wound));
        Assert.False(sew.Fits(wound));
        wound.Stuck.Clear();
        wound.Shut = true;
        Assert.False(sew.Fits(wound));
        Assert.False(sew.Fits(new Wound(Cut, "chest", null)));
    }

    [Theory]
    [InlineData(-1, 0.6f, 1)]
    [InlineData(0, 1f, 0)]
    [InlineData(2, 1.5f, 0)]
    public void GoodWorkHealsFasterAndBadWorkLeavesAScar(int care, float speed, int scars)
    {
        var list = new WoundList(new WoundHealingPrototype());
        var wound = list.Add(Cut, "chest", null, 30f);
        (wound.Shut, wound.Care, wound.Quiet) = (true, care, 10f);
        list.Heal(10f, 1f);
        Assert.Equal(30f - 10f * speed, wound.Damage, 1e-3f);
        list.Heal(100f, 1f);
        Assert.Empty(list.All);
        Assert.Equal(scars, list.Scars.Count);
    }

    [Fact]
    public void AWoundHeldOpenDoesNotHeal()
    {
        var list = new WoundList(new WoundHealingPrototype());
        list.Add(Cut, "chest", null, 5f).Layer = WoundLayer.Muscle;
        list.Heal(100f, 1f);
        Assert.Equal(5f, list.Damage(null), 1e-4f);
    }
}

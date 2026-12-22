using Arch.Core;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Events.Roll;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class ConditionRollTests
{
    private static DiceRoll Defense(Entity e)
    {
        var ev = new RollEvent(e, default, RollKind.Defense, Die.D20, -CombatRoll.DefenseHandicap, 2, null);
        ConditionRolls.OnRoll(e, ref ev);
        return ev.Dice;
    }

    [Fact]
    public void PainedAndHelplessDefendersRollLesserDiceAndKeepTheirBonus()
    {
        var world = World.Create();
        var well = world.Create(new NerveComponent());
        var pained = world.Create(new NerveComponent { PainLeft = 1f });
        var helpless = world.Create(new NerveComponent { PainLeft = 1f, UnconsciousLeft = 1f });
        var thing = world.Create();
        Assert.Equal(new DiceRoll(Die.D20, -CombatRoll.DefenseHandicap, 2), Defense(well));
        Assert.Equal(new DiceRoll(Die.D12, 0, 2), Defense(pained));
        Assert.Equal(new DiceRoll(Die.D10, 0, 2), Defense(helpless));
        Assert.Equal(new DiceRoll(Die.D10, 0, 2), Defense(thing));
        World.Destroy(world);
    }
}

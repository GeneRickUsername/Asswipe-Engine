using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>The result of an opposed ability contest.</summary>
public readonly record struct ContestResult(int ActorRoll, int DefenderRoll)
{
    /// <summary>The actor rolled higher (the defender wins ties).</summary>
    public bool ActorWins => ActorRoll > DefenderRoll;
    /// <summary>How far ahead the winner is (0 on a tie): what is applied to the loser.</summary>
    public int Margin => Math.Abs(ActorRoll - DefenderRoll);
}

/// <summary>
/// An opposed contest on an ability (strength or agility), from the Rolls and skills design: each side's roll is a d20p plus
/// the modifier its ability score gives plus whatever <see cref="AbilityModifierEvent"/> subscribers add, and the defender
/// gets a flat <see cref="DefenderBonus"/>. The higher roll wins; the difference is the margin.
/// </summary>
public static class AbilityContest
{
    public const int DefenderBonus = 6;

    /// <summary>The modifier an ability gives the fighter's roll: the score's own plus what the event's subscribers add.</summary>
    public static int ModifierOf(Entity e, Ability ability)
    {
        int score = AttributesComponent.Baseline;
        if (e.IsAlive() && e.Has<AttributesComponent>())
        {
            ref readonly var a = ref e.Get<AttributesComponent>();
            score = ability == Ability.Strength ? a.Strength : a.Agility;
        }
        var ev = new AbilityModifierEvent(e, ability);
        EventBus.Send(ref ev);
        return SkillRules.AbilityModifier(score) + ev.Modifier;
    }

    /// <summary>Rolls the contest: <paramref name="actor"/> against <paramref name="defender"/> on <paramref name="ability"/>.</summary>
    public static ContestResult Roll(ref SharedRandom random, Entity actor, Entity defender, Ability ability)
    {
        int actorRoll = RollSystem.RollPenetrating(ref random, 20, out _) + ModifierOf(actor, ability);
        int defenderRoll = RollSystem.RollPenetrating(ref random, 20, out _) + ModifierOf(defender, ability) + DefenderBonus;
        return new ContestResult(actorRoll, defenderRoll);
    }
}

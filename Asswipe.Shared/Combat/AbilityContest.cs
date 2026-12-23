using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>
/// An opposed contest on an ability (strength or agility), from the Rolls and skills design: each side's roll is a d20p plus
/// the modifier its ability score gives plus whatever <see cref="AbilityModifierEvent"/> subscribers add. The higher roll
/// wins; the difference is the margin.
/// </summary>
public static class AbilityContest
{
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
        int actorRoll = RollRules.For(actor, defender, RollKind.AbilityContest, ModifierOf(actor, ability),
            subject: ability.ToString()).Roll(ref random);
        int defenderRoll = RollRules.For(defender, actor, RollKind.AbilityContest, ModifierOf(defender, ability),
            subject: ability.ToString()).Roll(ref random);
        return new ContestResult(actorRoll, defenderRoll);
    }
}


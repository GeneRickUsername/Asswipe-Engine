using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Roll;

namespace Asswipe.Client.Systems.Roll;

public sealed class SkillContestSystem : EntitySystem
{
    private SharedRandom _fallback = new((uint)Random.Shared.Next());

    private static int Mastery(Entity e, string skill) =>
        e.Has<SkillsComponent>() ? e.Get<SkillsComponent>().MasteryOf(skill) : 0;

    public bool Opposed(Entity actor, string skill, Entity defender, string defense, int bonus, bool hideDefense, bool covert = false)
    {
        // bonus: the resisting side's default modifier (an item in the active hand), which events can change.
        var acting = RollRules.For(actor, defender, RollKind.Skill, Mastery(actor, skill), subject: skill);
        var resisting = RollRules.For(defender, actor, RollKind.SkillResist, Mastery(defender, defense), modifier: bonus, subject: defense);
        ref var random = ref (actor.Has<CombatActionComponent>() ? ref actor.Get<CombatActionComponent>().Random : ref _fallback);
        bool success = SkillRules.Opposed(ref random, acting, resisting, out int first, out int second);
        var shown = new ContestRollEvent
        {
            Kind = ContestKind.Skill, First = actor, Second = defender,
            FirstValue = first, SecondValue = second, HideSecond = hideDefense, HideFromDefender = covert && success
        };
        EventBus.Send(ref shown);
        return success;
    }
}

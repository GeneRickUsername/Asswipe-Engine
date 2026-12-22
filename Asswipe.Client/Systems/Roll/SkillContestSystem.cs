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
        ref var random = ref (actor.Has<CombatActionComponent>() ? ref actor.Get<CombatActionComponent>().Random : ref _fallback);
        bool success = SkillRules.Opposed(ref random, Mastery(actor, skill), Mastery(defender, defense) + bonus, out int first, out int second);
        var shown = new ContestRollEvent
        {
            Kind = ContestKind.Skill, First = actor, Second = defender,
            FirstValue = first, SecondValue = second, HideSecond = hideDefense, HideFromDefender = covert && success
        };
        EventBus.Send(ref shown);
        return success;
    }
}

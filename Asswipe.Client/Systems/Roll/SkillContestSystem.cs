using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Roll;
using Asswipe.Shared.Items;
using Asswipe.Shared.Systems.Skills;

namespace Asswipe.Client.Systems.Roll;

public sealed class SkillContestSystem : EntitySystem
{
    [Dependency] private SkillSystem _skills = default!;

    private SharedRandom _fallback = new((uint)Random.Shared.Next());

    /// <summary>
    /// Pickpocket against Observation, and shows the rolls. <paramref name="shared"/>: the random the server will roll with too
    /// (none offline: the thief's own). Returns whether the thief gets the item.
    /// </summary>
    public bool Pickpocket(Entity thief, Entity owner, bool inActiveHand, SharedRandom? shared)
    {
        if (!ItemContests.CanNoticePickpocket(owner))
            return true;

        int first, second;
        bool success;
        if (shared is { } random) success = ItemContests.Pickpocket(ref random, thief, owner, inActiveHand, out first, out second);
        else
        {
            ref var own = ref (thief.Has<CombatActionComponent>() ? ref thief.Get<CombatActionComponent>().Random : ref _fallback);
            success = ItemContests.Pickpocket(ref own, thief, owner, inActiveHand, out first, out second);
            _skills.PracticePickpocket(thief, owner);
        }
        var shown = new ContestRollEvent
        {
            Kind = ContestKind.Skill, First = thief, Second = owner,
            FirstValue = first, SecondValue = second, HideSecond = true, HideFromDefender = success
        };
        EventBus.Send(ref shown);
        return success;
    }
}

using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Shared.Items;

/// <summary>Who gets an item two characters want. Client and server call these with the same <see cref="SharedRolls"/> random.</summary>
public static class ItemContests
{
    /// <summary>Added to the owner's Observation when the item is in their active hand.</summary>
    public const int ActiveHandBonus = 20;
    /// <summary>Grabs stamped this close together are contested.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMilliseconds(150);

    private static int Mastery(Entity e, string skill) => e.Has<SkillsComponent>() ? e.Get<SkillsComponent>().MasteryOf(skill) : 0;

    /// <summary>
    /// False when <paramref name="owner"/> is in pain, unconscious, or dead — taking items from them auto-succeeds
    /// without rolling Pickpocket vs Observation.
    /// </summary>
    public static bool CanNoticePickpocket(Entity owner)
    {
        if (!owner.IsAlive() || owner.Has<DeadComponent>()) return false;
        if (owner.Has<NerveComponent>())
        {
            var nerve = owner.Get<NerveComponent>();
            if (nerve.InPain || nerve.Unconscious) return false;
        }
        return true;
    }

    /// <summary>Pickpocket against Observation: true when the thief gets it. Auto-succeeds without rolling if the owner cannot notice.</summary>
    public static bool Pickpocket(ref SharedRandom random, Entity thief, Entity owner, bool inActiveHand, out int thiefTotal, out int ownerTotal)
    {
        if (!CanNoticePickpocket(owner))
        {
            thiefTotal = 0;
            ownerTotal = 0;
            return true;
        }
        var picking = RollRules.For(thief, owner, RollKind.Skill, Mastery(thief, "Pickpocket"), subject: "Pickpocket");
        var noticing = RollRules.For(owner, thief, RollKind.SkillResist, Mastery(owner, "Observation"), inActiveHand ? ActiveHandBonus : 0,
            subject: "Observation");
        return SkillRules.Opposed(ref random, picking, noticing, out thiefTotal, out ownerTotal);
    }

    /// <summary>Two hands on one item: agility against agility. The later grab has to roll higher; a tie stays with the earlier one.</summary>
    public static ContestResult Grab(ref SharedRandom random, Entity later, Entity earlier) =>
        AbilityContest.Roll(ref random, later, earlier, Ability.Agility);
}

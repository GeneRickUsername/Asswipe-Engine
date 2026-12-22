using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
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

    /// <summary>Pickpocket against Observation: true when the thief gets it.</summary>
    public static bool Pickpocket(ref SharedRandom random, Entity thief, Entity owner, bool inActiveHand, out int thiefTotal, out int ownerTotal)
    {
        var picking = RollRules.For(thief, owner, RollKind.Skill, Mastery(thief, "Pickpocket"), subject: "Pickpocket");
        var noticing = RollRules.For(owner, thief, RollKind.SkillResist, Mastery(owner, "Observation"), inActiveHand ? ActiveHandBonus : 0,
            subject: "Observation");
        return SkillRules.Opposed(ref random, picking, noticing, out thiefTotal, out ownerTotal);
    }

    /// <summary>Two hands on one item: agility against agility. The later grab has to roll higher; a tie stays with the earlier one.</summary>
    public static ContestResult Grab(ref SharedRandom random, Entity later, Entity earlier) =>
        AbilityContest.Roll(ref random, later, earlier, Ability.Agility);
}

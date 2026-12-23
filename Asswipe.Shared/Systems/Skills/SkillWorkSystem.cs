using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Building;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Systems.Skills;

/// <summary>Rolls how well work done by hand turns out, and lets whoever did it learn from it. Building and surgery use it.</summary>
public sealed class SkillWorkSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private SharedRandom _random = new((uint)Random.Shared.Next(1, int.MaxValue));

    public static int MasteryOf(Entity actor, WorkmanshipPrototype rules) => actor.Has<SkillsComponent>() ? actor.Get<SkillsComponent>().MasteryOf(rules.Skill) : 0;

    /// <summary>All that counts for someone, before the roll.</summary>
    /// <param name="points">What they put in the branch the work belongs to.</param>
    /// <param name="other">The difficulty, the tool, and whatever else there is.</param>
    public int ChanceOf(Entity actor, WorkmanshipPrototype rules, int points, int other)
    {
        int ability = Proto.TryIndex<SkillPrototype>(rules.Skill) is { Abilities.Count: > 0 } skill ? skill.Abilities.Min(a => AbilityContest.ModifierOf(actor, a)) : 0;
        return MasteryOf(actor, rules) + ability + Math.Min(points, rules.MostPoints) * rules.PerPoint + other;
    }

    /// <summary>How it went, as in <see cref="Workmanship.Of"/>.</summary>
    public int? Roll(Entity actor, WorkmanshipPrototype rules, int chance, int difficulty)
    {
        int mastery = MasteryOf(actor, rules);
        int roll = RollRules.For(actor, Entity.Null, RollKind.SkillCheck, subject: rules.Skill).Roll(ref _random);
        Learn(actor, rules, mastery, Workmanship.Experience(mastery, difficulty, rules));
        return Workmanship.Of(chance, roll, mastery, rules);
    }

    private void Learn(Entity actor, WorkmanshipPrototype rules, int mastery, int experience)
    {
        if (experience <= 0) return;
        if (!actor.Has<SkillsComponent>()) AddComponent(actor, new SkillsComponent());
        var skills = actor.Get<SkillsComponent>();
        int gathered = skills.ExperienceOf(rules.Skill) + experience;
        if (Proto.TryIndex<SkillPrototype>(rules.Skill) is { } skill)
        {
            var die = RollRules.For(actor, Entity.Null, RollKind.SkillImprove, die: new Die(SkillRules.ImproveSides(mastery)), subject: rules.Skill);
            SkillRules.TryImprove(ref _random, ref mastery, ref gathered, skill.ExperienceCost, die);
        }
        (skills.Skills ??= new())[rules.Skill] = mastery;
        (skills.CurrentExperience ??= new())[rules.Skill] = gathered;
        actor.Set(skills);
        DirtyReliable<SkillsComponent>(actor);
    }

    /// <summary>Sets someone's mastery, for tests and the console.</summary>
    public void SetMastery(Entity actor, WorkmanshipPrototype rules, int mastery)
    {
        if (!actor.Has<SkillsComponent>()) AddComponent(actor, new SkillsComponent());
        (actor.Get<SkillsComponent>().Skills ??= new())[rules.Skill] = Math.Clamp(mastery, 0, SkillRules.MaxMastery);
    }
}

using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Building;
using Asswipe.Shared.Prototypes.Building;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Systems.Building;

/// <summary>The construction skill: rolls how well each step is done, and learns from it. Only where the world runs.</summary>
public sealed class BuildSkillSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private WorkmanshipPrototype? _rules;
    private SharedRandom _random = new((uint)Random.Shared.Next(1, int.MaxValue));

    public WorkmanshipPrototype Rules => _rules ??= Proto.TryIndex<WorkmanshipPrototype>(WorkmanshipPrototype.DefaultId) ?? new WorkmanshipPrototype();

    public int MasteryOf(Entity actor) => actor.Has<SkillsComponent>() ? actor.Get<SkillsComponent>().MasteryOf(Rules.Skill) : 0;

    /// <summary>All that counts for a builder on a step, before the roll.</summary>
    public int ChanceOf(Entity actor, BuildStepPrototype step, int tool)
    {
        int ability = Proto.TryIndex<SkillPrototype>(Rules.Skill) is { Abilities.Count: > 0 } skill ? skill.Abilities.Min(a => AbilityContest.ModifierOf(actor, a)) : 0;
        int points = actor.Has<BuilderComponent>() ? Math.Min(actor.Get<BuilderComponent>().In(step.Branch), Rules.MostPoints) : 0;
        return MasteryOf(actor) + ability + points * Rules.PerPoint + step.Difficulty + tool;
    }

    [Event]
    public void OnRoll(ref BuildRollEvent ev)
    {
        int mastery = MasteryOf(ev.Actor);
        int roll = RollRules.For(ev.Actor, Entity.Null, RollKind.SkillCheck, subject: Rules.Skill).Roll(ref _random);
        ev.Quality = Workmanship.Of(ChanceOf(ev.Actor, ev.Step, ev.Tool), roll, mastery, Rules);
        Learn(ev.Actor, mastery, Workmanship.Experience(mastery, ev.Step.Difficulty, Rules));
    }

    private void Learn(Entity actor, int mastery, int experience)
    {
        if (experience <= 0) return;
        if (!actor.Has<SkillsComponent>()) AddComponent(actor, new SkillsComponent());
        var skills = actor.Get<SkillsComponent>();
        int gathered = skills.ExperienceOf(Rules.Skill) + experience;
        if (Proto.TryIndex<SkillPrototype>(Rules.Skill) is { } skill)
        {
            var die = RollRules.For(actor, Entity.Null, RollKind.SkillImprove, die: new Die(SkillRules.ImproveSides(mastery)), subject: Rules.Skill);
            SkillRules.TryImprove(ref _random, ref mastery, ref gathered, skill.ExperienceCost, die);
        }
        (skills.Skills ??= new())[Rules.Skill] = mastery;
        (skills.CurrentExperience ??= new())[Rules.Skill] = gathered;
        actor.Set(skills);
        DirtyReliable<SkillsComponent>(actor);
    }

    /// <summary>Points a builder still has to spend.</summary>
    public int PointsLeft(Entity actor) =>
        Workmanship.PointsEarned(MasteryOf(actor)) - (actor.Has<BuilderComponent>() ? actor.Get<BuilderComponent>().Points?.Values.Sum() ?? 0 : 0);

    /// <summary>Spends a point on a branch. False: none left, or the branch is full.</summary>
    public bool Specialize(Entity actor, BuildBranch branch)
    {
        if (PointsLeft(actor) <= 0) return false;
        var builder = actor.Has<BuilderComponent>() ? actor.Get<BuilderComponent>() : new BuilderComponent();
        if (builder.In(branch) >= Rules.MostPoints) return false;
        (builder.Points ??= new())[branch] = builder.In(branch) + 1;
        if (!actor.Has<BuilderComponent>()) AddComponent(actor, builder);
        else
        {
            actor.Set(builder);
            DirtyReliable<BuilderComponent>(actor);
        }
        return true;
    }
}

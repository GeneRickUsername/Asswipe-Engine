using Arch.Core.Extensions;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Building;
using Asswipe.Shared.Prototypes.Building;
using Asswipe.Shared.Systems.Skills;

namespace Asswipe.Shared.Systems.Building;

/// <summary>The construction skill: rolls how well each step is done, and learns from it. Only where the world runs.</summary>
public sealed class BuildSkillSystem : EntitySystem
{
    [Dependency] private SkillWorkSystem _work = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private WorkmanshipPrototype? _rules;
    public WorkmanshipPrototype Rules => _rules ??= Proto.TryIndex<WorkmanshipPrototype>(WorkmanshipPrototype.DefaultId) ?? new WorkmanshipPrototype();

    public int MasteryOf(Entity actor) => SkillWorkSystem.MasteryOf(actor, Rules);

    /// <summary>All that counts for a builder on a step, before the roll.</summary>
    public int ChanceOf(Entity actor, BuildStepPrototype step, int tool) =>
        _work.ChanceOf(actor, Rules, actor.Has<BuilderComponent>() ? actor.Get<BuilderComponent>().In(step.Branch) : 0, step.Difficulty + tool);

    [Event]
    public void OnRoll(ref BuildRollEvent ev) => ev.Quality = _work.Roll(ev.Actor, Rules, ChanceOf(ev.Actor, ev.Step, ev.Tool), ev.Step.Difficulty);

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

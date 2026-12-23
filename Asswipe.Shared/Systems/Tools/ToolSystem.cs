using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Tools;
using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Tools;
using Asswipe.Shared.Prototypes.Tools;

namespace Asswipe.Shared.Systems.Tools;

/// <summary>What the thing in a hand is good for, and whether it will do for a piece of work.</summary>
public sealed class ToolSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private ToolRulesPrototype? _rules;

    public ToolRulesPrototype Rules => _rules ??= Proto.TryIndex<ToolRulesPrototype>(ToolRulesPrototype.DefaultId) ?? new ToolRulesPrototype();

    [Event]
    public void OnRatings(Entity<ToolComponent> ent, ref ToolRatingsEvent ev) => ev.Add(ent.Comp.Ratings);

    /// <summary>What an item can do, or a bare hand for <see cref="Entity.Null"/>.</summary>
    public ToolRatingsEvent Of(Entity item)
    {
        var ev = new ToolRatingsEvent();
        if (item == Entity.Null) ev.Add(Rules.BareHand);
        else if (SkeletonHierarchy.IsAlive(item)) EventBus.Raise(item, ref ev);
        return ev;
    }

    public ToolFit Fit(Entity item, IReadOnlyDictionary<ToolRating, int> needs)
    {
        var tool = Of(item);
        return ToolFit.Of(tool.Ratings, needs, Rules, tool.Quality);
    }

    /// <summary>The same for a <see cref="ToolStepPrototype"/>. One that doesn't exist can't be done.</summary>
    public ToolFit Fit(Entity item, string step) => Proto.TryIndex<ToolStepPrototype>(step) is { } work ? Fit(item, work.Needs) : default;

    /// <summary>Seconds a step takes with an item, or null when it can't do it.</summary>
    public float? Seconds(Entity item, string step) =>
        Proto.TryIndex<ToolStepPrototype>(step) is { } work && Fit(item, work.Needs) is { Able: true } fit ? fit.Seconds(work.Seconds, Rules) : null;
}

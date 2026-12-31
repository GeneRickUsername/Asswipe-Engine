namespace Asswipe.Shared.EntityEffects.Conditions;

/// <summary>
/// Holds when the fluid or reaction is inside one of the named body containers (e.g. <c>Stomach</c>, <c>Bloodstream</c>,
/// <c>Bladder</c>), allowing YAML-authored fluid effects to distinguish stomach chemistry from bloodstream metabolism.
/// </summary>
public sealed class InContainer : EntityEffectCondition
{
    public List<string> Containers { get; set; } = new();

    protected override bool Test(in EntityEffectArgs args)
    {
        if (args.Container == null || Containers.Count == 0) return false;
        string id = args.Container.Id;
        for (int i = 0; i < Containers.Count; i++)
            if (string.Equals(Containers[i], id, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}

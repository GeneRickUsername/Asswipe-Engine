using Asswipe.Shared.Engine;
using Asswipe.Shared.EntityEffects;

namespace Asswipe.Shared.Systems.EntityEffects;

/// <summary>
/// Applies <see cref="EntityEffect"/>s: checks their conditions and chance, then raises their event on the target, where
/// the systems that handle it for the target's components do the work (see <see cref="EntityEffect"/>).
/// </summary>
public sealed class EntityEffectSystem : EntitySystem
{
    /// <summary>Applies one effect. False when a condition failed, the chance missed or the target is gone.</summary>
    public bool TryApply(EntityEffect effect, in EntityEffectArgs args)
    {
        if (args.Target == Entity.Null || !Core.World.IsAlive(args.Target)) return false;
        foreach (var condition in effect.Conditions)
            if (!condition.Holds(args)) return false;
        if (effect.Probability < 1f && Random.Shared.NextSingle() >= effect.Probability) return false;
        effect.RaiseEvent(args.Target, args);
        return true;
    }

    /// <summary>Applies each effect in turn. Returns how many applied.</summary>
    public int Apply(IReadOnlyList<EntityEffect> effects, in EntityEffectArgs args)
    {
        int applied = 0;
        for (int i = 0; i < effects.Count; i++)
            if (TryApply(effects[i], args)) applied++;
        return applied;
    }
}

using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Body;

/// <summary>Looking up how well a body's organs work, for the shared systems (the stomach, the liver, the fluids).</summary>
public static class OrganWork
{
    /// <summary>
    /// Takes health from an organ without a blow (oxygen starvation, overpressure, a toxin), remembered as
    /// <paramref name="cause"/>: if it is the brain, that is how the character died. Returns the points taken.
    /// </summary>
    public static float Wear(Entity organ, float damage, string cause)
    {
        if (damage <= 0f || !SkeletonHierarchy.IsAlive(organ) || !organ.Has<OrganComponent>()) return 0f;
        ref var c = ref organ.Get<OrganComponent>();
        if (c.Health <= 0f) return 0f;
        float dealt = MathF.Min(c.Health, damage);
        c.Health -= dealt;
        c.LastCause = cause;
        return dealt;
    }

    /// <summary>
    /// How well the first organ of <paramref name="kind"/> works (0..1: integrity less pain shock), and the organ's entity.
    /// 1 and no organ when the body has none (a body without a plan works fully).
    /// </summary>
    public static float Efficiency(Entity rig, OrganKind kind, out Entity organ)
    {
        organ = Entity.Null;
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<BodyComponent>()) return 1f;
        var organs = rig.Get<BodyComponent>().OrganEntities;
        if (organs == null) return 1f;
        float shock = rig.Has<NerveComponent>() ? rig.Get<NerveComponent>().Shock : 0f;
        foreach (var o in organs)
        {
            if (!SkeletonHierarchy.IsAlive(o) || !o.Has<OrganComponent>()) continue;
            var c = o.Get<OrganComponent>();
            if (c.Kind != kind) continue;
            organ = o;
            return c.Efficiency(shock);
        }
        return 1f;
    }
}

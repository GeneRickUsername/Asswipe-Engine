using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.EntityEffects.Effects;

namespace Asswipe.Shared.Systems.Body;

/// <summary>What <see cref="Burn"/> does to a body.</summary>
public sealed class BurnSystem : EntitySystem
{
    [Event]
    private void OnBurnLimbs(Entity<LimbConditionComponent> ent, ref EntityEffectEvent<Burn> args)
    {
        float damage = args.Effect.Damage * args.Args.Scale;
        foreach (var limb in Enum.GetValues<Limb>()) WoundWork.Hurt(ent.Owner, "Burn", limb, damage);
    }

    [Event]
    private void OnBurnNerves(Entity<NerveComponent> ent, ref EntityEffectEvent<Burn> args) => ent.Comp.PendingPain += args.Effect.Pain * args.Args.Scale;
}

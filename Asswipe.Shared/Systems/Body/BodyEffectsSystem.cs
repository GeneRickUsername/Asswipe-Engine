using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.EntityEffects.Effects;

namespace Asswipe.Shared.Systems.Body;

/// <summary>
/// What a body does with the <see cref="EntityEffect"/>s its fluids apply (FluidSystem, from
/// <see cref="Asswipe.Shared.Prototypes.Body.FluidPrototype.Effects"/>):
/// <list type="bullet">
/// <item><see cref="RegenerateBlood"/>, on the <see cref="FluidContainersComponent"/>: makes blood in the fluid's container
/// (and CirculationComponent's blood) from the fluid and what it requires, while the body is short.</item>
/// <item><see cref="HealBody"/>, on the <see cref="BodyComponent"/>: heals hurt limbs and organs with the fluid, shared
/// evenly, as far as the blood's oxygen lets them.</item>
/// </list>
/// </summary>
public sealed class BodyEffectsSystem : EntitySystem
{
    [Event]
    private void OnRegenerateBlood(Entity<FluidContainersComponent> ent, ref EntityEffectEvent<RegenerateBlood> args)
    {
        var a = args.Args;
        var fx = args.Effect;
        if (a.Container is not { } c || a.Fluid == null || !ent.Owner.Has<CirculationComponent>()) return;
        ref var circ = ref ent.Owner.Get<CirculationComponent>();
        if (!circ.Initialized || circ.Blood >= circ.MaxBlood) return;

        // As much as the rate allows, the body is short of, and this fluid and the ones it needs last.
        float make = MathF.Min(fx.Rate * a.Scale, circ.MaxBlood - circ.Blood);
        if (fx.PerLitre > 0f) make = MathF.Min(make, c.Get(a.Fluid) / fx.PerLitre);
        foreach (var (id, per) in fx.Requires)
            if (per > 0f) make = MathF.Min(make, c.Get(id) / per);
        if (make <= 1e-7f) return;

        c.Add(a.Fluid, -make * fx.PerLitre);
        foreach (var (id, per) in fx.Requires)
            if (per > 0f) c.Add(id, -make * per);
        c.Add(fx.Product, make);
        circ.Blood = MathF.Min(circ.MaxBlood, circ.Blood + make);
        ent.Comp.LastRegen += make;
    }

    [Event]
    private void OnHealBody(Entity<BodyComponent> ent, ref EntityEffectEvent<HealBody> args)
    {
        var a = args.Args;
        var fx = args.Effect;
        var e = ent.Owner;
        float have = a.Available;
        if (have <= 0f || fx.Rate <= 0f) return;
        float oxygen = fx.NeedsOxygen && e.Has<CirculationComponent>() ? Math.Clamp(e.Get<CirculationComponent>().Oxygen, 0f, 1f) : 1f;
        float budget = fx.Rate * a.Scale * oxygen;
        if (fx.PerPoint > 0f) budget = MathF.Min(budget, have / fx.PerPoint);
        if (budget <= 0f) return;

        // Count what is hurt, then share the budget evenly.
        int hurt = 0;
        bool limbs = e.Has<LimbConditionComponent>();
        if (limbs)
        {
            var l = e.Get<LimbConditionComponent>();
            if (l.ArmL > 0f) hurt++;
            if (l.ArmR > 0f) hurt++;
            if (l.LegL > 0f) hurt++;
            if (l.LegR > 0f) hurt++;
        }
        var organs = FluidSystem.Organs(e);
        foreach (var o in organs)
        {
            if (!SkeletonHierarchy.IsAlive(o) || !o.Has<OrganComponent>()) continue;
            var oc = o.Get<OrganComponent>();
            if (!oc.Destroyed && oc.Health < oc.MaxHealth) hurt++;
        }
        if (hurt == 0) return;

        float each = budget / hurt, healed = 0f;
        if (limbs)
        {
            ref var l = ref e.Get<LimbConditionComponent>();
            healed += HealLimb(ref l.ArmL, each) + HealLimb(ref l.ArmR, each) + HealLimb(ref l.LegL, each) + HealLimb(ref l.LegR, each);
        }
        foreach (var o in organs)
        {
            if (!SkeletonHierarchy.IsAlive(o) || !o.Has<OrganComponent>()) continue;
            ref var oc = ref o.Get<OrganComponent>();
            if (oc.Destroyed || oc.Health >= oc.MaxHealth) continue;
            float add = MathF.Min(each, oc.MaxHealth - oc.Health);
            oc.Health += add;
            healed += add;
        }

        if (a.Container != null && a.Fluid != null) a.Container.Add(a.Fluid, -healed * fx.PerPoint);
        if (e.Has<FluidContainersComponent>()) e.Get<FluidContainersComponent>().LastHealed += healed;
    }

    private static float HealLimb(ref float damage, float amount)
    {
        if (damage <= 0f) return 0f;
        float h = MathF.Min(damage, amount);
        damage -= h;
        return h;
    }
}

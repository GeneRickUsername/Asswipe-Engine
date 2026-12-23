using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.EntityEffects;
using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.EntityEffects.Effects;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Systems.Body;

/// <summary>
/// The body's part of its fluids, kept out of the plain containers (FluidSystem). On each <see cref="FluidTickEvent"/>:
/// <list type="number">
/// <item><see cref="BloodstreamComponent"/>: the blood container follows <see cref="CirculationComponent.Blood"/>
/// (bleeding takes the same share of everything in it; a refill comes in oxygenated) and the body's reserves make blood
/// back at <see cref="BloodstreamComponent.ReserveBloodRegen"/>.</item>
/// <item><see cref="MetabolizerComponent"/>, while alive: every fluid applies its
/// <see cref="Asswipe.Shared.Prototypes.Body.FluidPrototype.Effects"/> to the entity, once per container it is in.</item>
/// <item><see cref="BloodstreamComponent"/>: the blood splits into oxygenated and deoxygenated by
/// <see cref="CirculationComponent.Saturation"/> (the lungs load the blood; the body and the limbs use it).</item>
/// </list>
/// And the effects a body handles:
/// <list type="bullet">
/// <item><see cref="RegenerateBlood"/>, on the <see cref="BloodstreamComponent"/>: makes blood in the bloodstream (and
/// CirculationComponent's blood) from the fluid and what it requires, while the body is short.</item>
/// <item><see cref="HealBody"/>, on the <see cref="BodyComponent"/>: heals hurt limbs and organs with the fluid, shared
/// evenly, as far as the blood's oxygen lets them.</item>
/// <item><see cref="DamageOrgans"/>, on the <see cref="BodyComponent"/>: the fluid eats at the organs.</item>
/// <item><see cref="CausePain"/>, on the <see cref="NerveComponent"/>: the fluid hurts.</item>
/// <item><see cref="Neutralize"/>, on the <see cref="MetabolizerComponent"/>: the body breaks the fluid down.</item>
/// </list>
/// An organ also tells the fluid container attached to it how whole it is (<see cref="FluidContainerIntegrityEvent"/>:
/// its function), so a hurt stomach leaks.
/// </summary>
public sealed class BodyFluidSystem : EntitySystem
{
    [Dependency] private EntityEffectSystem _effects = default!;
    private readonly List<string> _keys = new();

    [Event]
    private void OnFluidTick(Entity<FluidContainersComponent> ent, ref FluidTickEvent ev)
    {
        var e = ent.Owner;
        var live = ent.Comp.Live;
        if (live == null) return;

        FluidContainer? blood = null;
        if (e.Has<BloodstreamComponent>())
        {
            ref var bs = ref e.Get<BloodstreamComponent>();
            bs.LastRegen = 0f;
            blood = ent.Comp.Get(bs.Container);
            if (blood != null) SyncBlood(e, ref bs, blood, ev.Dt, ev.Dead);
            if (blood != null) Overpressure(e, ref bs, blood, ev.Dt, ev.Dead);
        }

        if (e.Has<MetabolizerComponent>())
        {
            e.Get<MetabolizerComponent>().LastHealed = 0f;
            if (!ev.Dead)
            {
                var only = e.Get<MetabolizerComponent>().Containers;
                foreach (var c in live)
                    if (only == null || only.Count == 0 || only.Contains(c.Id, StringComparer.OrdinalIgnoreCase))
                        Metabolize(e, c, ev.Dt);
            }
        }

        if (blood != null) Oxygenate(e, blood, ev.Dead);
    }

    /// <summary>
    /// Applies the <see cref="Asswipe.Shared.Prototypes.Body.FluidPrototype.Effects"/> of every fluid in <paramref name="c"/>
    /// to <paramref name="e"/> for <paramref name="dt"/> seconds.
    /// </summary>
    public void Metabolize(Entity e, FluidContainer c, float dt)
    {
        if (c.Contents.Count == 0) return;
        _keys.Clear();
        _keys.AddRange(c.Contents.Keys);
        foreach (var id in _keys)
        {
            if (Proto.TryIndex<FluidPrototype>(id) is not { Effects.Count: > 0 } fluid) continue;
            float have = c.Get(id);
            if (have <= 0f) continue;
            _effects.Apply(fluid.Effects, new EntityEffectArgs(e, dt, c, id, have));
        }
    }

    // =========================================================================================================
    // Bloodstream
    // =========================================================================================================

    private static void SyncBlood(Entity e, ref BloodstreamComponent bs, FluidContainer blood, float dt, bool dead)
    {
        // No circulation to follow (a body without a heart model): the blood keeps itself.
        if (!e.Has<CirculationComponent>()) return;
        ref var circ = ref e.Get<CirculationComponent>();
        if (!circ.Initialized) return;

        // A bigger body's bloodstream holds more: room for its blood plus the plasma around it.
        blood.Capacity = MathF.Max(blood.Definition.Capacity, circ.MaxBlood * bs.CapacityPerBlood);

        float inStream = blood.Get(BloodstreamComponent.OxygenatedBlood) + blood.Get(BloodstreamComponent.DeoxygenatedBlood);
        if (circ.Blood < inStream - 1e-5f)
            blood.RemoveShare(1f - circ.Blood / MathF.Max(1e-5f, inStream)); // bleeding: the plasma carries everything out with it
        else if (circ.Blood > inStream + 1e-5f)
            blood.Add(BloodstreamComponent.OxygenatedBlood, circ.Blood - inStream); // refilled from outside (a heal, a respawn)

        if (!dead && circ.Blood < circ.MaxBlood && bs.ReserveBloodRegen > 0f)
        {
            // The body's reserves, fed or not; fluids add to it with their RegenerateBlood effects.
            float made = MathF.Min(bs.ReserveBloodRegen * dt, circ.MaxBlood - circ.Blood);
            blood.Add(BloodstreamComponent.DeoxygenatedBlood, made);
            circ.Blood += made;
            bs.LastRegen += made;
        }
    }

    /// <summary>
    /// A bloodstream filled past its capacity (pumped full of fluid) presses on everything: each organ loses health and each
    /// limb takes damage, by how far over it is (a little is harmless, a litre or two is not) and by the organ's own
    /// sensitivity. Nothing is clamped or refused: the fluid stays, and the hurt body is the consequence. A brain worn to
    /// nothing this way is the death ("overpressure").
    /// </summary>
    private static void Overpressure(Entity e, ref BloodstreamComponent bs, FluidContainer blood, float dt, bool dead)
    {
        bs.Overfill = MathF.Max(0f, blood.Volume - blood.Capacity);
        if (dead || bs.Overfill <= bs.PressureTolerance || bs.PressureRate <= 0f) return;
        float t = Math.Clamp((bs.Overfill - bs.PressureTolerance) / MathF.Max(1e-3f, bs.PressureSevere - bs.PressureTolerance), 0f, 1f);
        float rate = bs.PressureRate * t * t * (3f - 2f * t) * dt;
        if (e.Has<BodyComponent>() && e.Get<BodyComponent>().OrganEntities is { } organs)
            foreach (var o in organs)
                if (SkeletonHierarchy.IsAlive(o) && o.Has<OrganComponent>())
                    OrganWork.Wear(o, rate * o.Get<OrganComponent>().PressureSensitivity, "overpressure");
        if (e.Has<LimbConditionComponent>())
        {
            ref var l = ref e.Get<LimbConditionComponent>();
            l.ArmL += rate; l.ArmR += rate; l.LegL += rate; l.LegR += rate;
        }
    }

    /// <summary>The lungs load it and the tissues use it: the oxygenated share of the blood follows its oxygen.</summary>
    private static void Oxygenate(Entity e, FluidContainer blood, bool dead)
    {
        if (!e.Has<CirculationComponent>()) return;
        ref var circ = ref e.Get<CirculationComponent>();
        if (!circ.Initialized) return;
        float total = blood.Get(BloodstreamComponent.OxygenatedBlood) + blood.Get(BloodstreamComponent.DeoxygenatedBlood);
        float oxygen = dead ? 0f : Math.Clamp(circ.Saturation, 0f, 1f);
        blood.Contents.Remove(BloodstreamComponent.OxygenatedBlood);
        blood.Contents.Remove(BloodstreamComponent.DeoxygenatedBlood);
        blood.Add(BloodstreamComponent.OxygenatedBlood, total * oxygen);
        blood.Add(BloodstreamComponent.DeoxygenatedBlood, total * (1f - oxygen));
    }

    // =========================================================================================================
    // Organs
    // =========================================================================================================

    /// <summary>An organ holding a fluid container: the container is as whole as the organ works.</summary>
    [Event]
    private void OnOrganIntegrity(Entity<OrganComponent> ent, ref FluidContainerIntegrityEvent ev) =>
        ev.Integrity = MathF.Min(ev.Integrity, ent.Comp.Function);

    /// <summary>The body's organ entities; none until they are spawned.</summary>
    public static IReadOnlyList<Entity> Organs(Entity e) =>
        e.Has<BodyComponent>() ? (IReadOnlyList<Entity>?)e.Get<BodyComponent>().OrganEntities ?? Array.Empty<Entity>() : Array.Empty<Entity>();

    // =========================================================================================================
    // Effects
    // =========================================================================================================

    [Event]
    private void OnRegenerateBlood(Entity<BloodstreamComponent> ent, ref EntityEffectEvent<RegenerateBlood> args)
    {
        var a = args.Args;
        var fx = args.Effect;
        if (a.Container is not { } c || a.Fluid == null || !ent.Owner.Has<CirculationComponent>()) return;
        // The blood goes into the bloodstream, wherever the fluid feeding it is.
        if (!ent.Owner.Has<FluidContainersComponent>() || ent.Owner.Get<FluidContainersComponent>().Get(ent.Comp.Container) is not { } blood) return;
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
        blood.Add(fx.Product, make);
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
        var organs = Organs(e);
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
        if (e.Has<MetabolizerComponent>()) e.Get<MetabolizerComponent>().LastHealed += healed;
    }

    [Event]
    private void OnCausePain(Entity<NerveComponent> ent, ref EntityEffectEvent<CausePain> args)
    {
        float pain = args.Args.Available * args.Effect.PerLitre * args.Args.Scale;
        if (pain > 0f) ent.Comp.PendingPain += pain;
    }

    [Event]
    private void OnDamageOrgans(Entity<BodyComponent> ent, ref EntityEffectEvent<DamageOrgans> args)
    {
        var fx = args.Effect;
        float damage = args.Args.Available * fx.PerLitre * args.Args.Scale;
        if (damage <= 0f) return;
        var organs = Organs(ent.Owner);
        int n = 0;
        foreach (var o in organs)
            if (Hits(o, fx)) n++;
        if (n == 0) return;
        foreach (var o in organs)
        {
            if (!Hits(o, fx)) continue;
            ref var oc = ref o.Get<OrganComponent>();
            oc.Health = MathF.Max(0f, oc.Health - damage / n);
        }
    }

    private static bool Hits(Entity organ, DamageOrgans fx)
    {
        if (!SkeletonHierarchy.IsAlive(organ) || !organ.Has<OrganComponent>()) return false;
        var oc = organ.Get<OrganComponent>();
        return !oc.Destroyed && (fx.Kinds.Count == 0 || fx.Kinds.Contains(oc.Kind));
    }

    [Event]
    private void OnNeutralize(Entity<MetabolizerComponent> ent, ref EntityEffectEvent<Neutralize> args)
    {
        var a = args.Args;
        if (a.Container is not { } c || a.Fluid == null) return;
        float gone = -c.Add(a.Fluid, -c.Get(a.Fluid) * Math.Clamp(args.Effect.Rate * a.Scale, 0f, 1f));
        if (gone > 0f && !string.IsNullOrEmpty(args.Effect.Into)) c.Add(args.Effect.Into, gone);
    }

    private static float HealLimb(ref float damage, float amount)
    {
        if (damage <= 0f) return 0f;
        float h = MathF.Min(damage, amount);
        damage -= h;
        return h;
    }
}

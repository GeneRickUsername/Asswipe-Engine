using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Systems.Body;

/// <summary>
/// Ticks every <see cref="FluidContainersComponent"/> once a second (shared: client and server run the same rules):
/// <list type="bullet">
/// <item><b>Reactions</b>: fluids that share a container react by their <see cref="FluidPrototype.Reactions"/> (water and
/// hydrochloric acid in the stomach make gastric acid).</item>
/// <item><b>Absorption</b>: a container with <c>absorbInto</c> passes its absorbable fluids on (the stomach feeds water
/// and nutrients into the bloodstream).</item>
/// <item><b>Leaks</b>: a container inside a damaged organ loses its contents by how hurt the organ is; corrosive fluids
/// that leak hurt (pain).</item>
/// <item><b>Production</b>: fluids a container makes by itself (cerebrospinal fluid) refill toward their starting amount.</item>
/// <item><b>Blood</b>: the bloodstream follows <see cref="CirculationComponent.Blood"/>. Blood lost to bleeding takes the
/// same share of everything in the bloodstream; blood comes back at <see cref="FluidContainersComponent.BloodRegenRate"/>
/// from the water and nutrients in it (slower without); and its oxygen (<see cref="CirculationComponent.Oxygen"/>) splits
/// it into oxygenated and deoxygenated blood.</item>
/// <item><b>Healing</b>: nutrients in the blood heal hurt limbs (<see cref="LimbConditionComponent"/>) and organs
/// (<see cref="OrganComponent"/>, not destroyed ones), on top of their own slow healing, as far as the oxygen lets them.</item>
/// </list>
/// Runs at Main / -50 (after CirculationSystem has bled this frame).
/// </summary>
public sealed class FluidSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -50;

    /// <summary>Seconds between ticks.</summary>
    public const float TickInterval = 1f;

    private readonly QueryDescription _query = new QueryDescription().WithAll<FluidContainersComponent>();
    private readonly List<Entity> _scratch = new();
    private readonly List<string> _keys = new();

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        _scratch.Clear();
        Core.World.Query(in _query, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            ref var f = ref e.Get<FluidContainersComponent>();
            Init(ref f);
            f.TickTimer += deltaTime;
            // Never more than a few catch-up ticks after a long frame (loading, a breakpoint).
            int ticks = 0;
            while (f.TickTimer >= TickInterval && ticks++ < 4)
            {
                f.TickTimer -= TickInterval;
                Tick(e, TickInterval);
            }
            if (f.TickTimer >= TickInterval) f.TickTimer = 0f;
        }
    }

    /// <summary>One fluid tick of <paramref name="dt"/> seconds for one body (tests call it directly).</summary>
    public void Tick(Entity e, float dt)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<FluidContainersComponent>()) return;
        ref var f = ref e.Get<FluidContainersComponent>();
        Init(ref f);
        bool dead = e.Has<DeadComponent>();
        f.LastHealed = 0f;
        f.LastRegen = 0f;

        // A bigger body's bloodstream holds more: room for its blood plus the plasma around it.
        if (f.Get(FluidContainersComponent.Bloodstream) is { } stream && e.Has<CirculationComponent>())
            stream.Capacity = MathF.Max(stream.Definition.Capacity, e.Get<CirculationComponent>().MaxBlood * 1.4f);

        foreach (var c in f.Live!)
        {
            React(c, dt);
            Leak(e, c, dt);
            if (!dead) Produce(c, dt);
        }
        if (!dead)
            foreach (var c in f.Live!)
                if (!string.IsNullOrEmpty(c.Definition.AbsorbInto) && f.Get(c.Definition.AbsorbInto) is { } into && into != c)
                    Absorb(c, into, dt);

        if (f.Get(FluidContainersComponent.Bloodstream) is { } blood)
        {
            SyncBlood(e, ref f, blood, dt, dead);
            if (!dead) Heal(e, ref f, blood, dt);
        }
    }

    // =========================================================================================================
    // Containers
    // =========================================================================================================

    /// <summary>Reacts the fluids in one container for <paramref name="dt"/> seconds (by their <see cref="FluidPrototype.Reactions"/>).</summary>
    public void React(FluidContainer c, float dt)
    {
        if (c.Contents.Count < 2) return;
        _keys.Clear();
        _keys.AddRange(c.Contents.Keys);
        foreach (var id in _keys)
        {
            if (Proto.TryIndex<FluidPrototype>(id) is not { } fluid || fluid.Reactions.Count == 0) continue;
            foreach (var r in fluid.Reactions)
            {
                if (string.IsNullOrEmpty(r.With) || string.Equals(r.With, id, StringComparison.Ordinal)) continue;
                float have = c.Get(id), other = c.Get(r.With);
                float ratio = MathF.Max(1e-4f, r.Ratio);
                if (have <= 0f || other <= 0f) continue;
                // x litres of this fluid with x × ratio of the other, limited by whichever runs out first.
                float x = MathF.Min(have, other / ratio) * Math.Clamp(r.Rate * dt, 0f, 1f);
                if (x <= 1e-7f) continue;
                c.Add(id, -x);
                c.Add(r.With, -x * ratio);
                float total = 0f;
                foreach (var share in r.Products.Values) total += MathF.Max(0f, share);
                if (total <= 0f) continue;
                float volume = x + x * ratio;
                foreach (var (product, share) in r.Products)
                    if (share > 0f) c.Add(product, volume * share / total);
            }
        }
    }

    private void Leak(Entity e, FluidContainer c, float dt)
    {
        var def = c.Definition;
        if (def.Organ == OrganKind.Other || def.LeakRate <= 0f) return;
        float function = OrganFunction(e, def.Organ);
        if (function >= 0.999f) return;
        float share = Math.Clamp(def.LeakRate * (1f - function) * dt, 0f, 1f);
        float pain = 0f;
        foreach (var (id, litres) in c.Contents)
            if (Proto.TryIndex<FluidPrototype>(id) is { Corrosive: > 0f } fluid)
                pain += litres * share * fluid.Corrosive;
        c.RemoveShare(share);
        if (pain > 0f && e.Has<NerveComponent>() && !e.Has<DeadComponent>()) e.Get<NerveComponent>().Pain += pain;
    }

    private static void Produce(FluidContainer c, float dt)
    {
        foreach (var (id, rate) in c.Definition.Produce)
        {
            if (rate <= 0f) continue;
            float target = c.Definition.Contents.TryGetValue(id, out var start) ? start : c.Capacity;
            float room = MathF.Min(target - c.Get(id), c.Capacity - c.Volume);
            if (room > 0f) c.Add(id, MathF.Min(room, rate * dt));
        }
    }

    private void Absorb(FluidContainer from, FluidContainer into, float dt)
    {
        float share = Math.Clamp(from.Definition.AbsorbRate * dt, 0f, 1f);
        if (share <= 0f) return;
        _keys.Clear();
        _keys.AddRange(from.Contents.Keys);
        foreach (var id in _keys)
        {
            if (Proto.TryIndex<FluidPrototype>(id) is not { Absorbable: true }) continue;
            float room = into.Capacity - into.Volume;
            if (room <= 0f) return;
            float moved = -from.Add(id, -MathF.Min(room, from.Get(id) * share));
            into.Add(id, moved);
        }
    }

    // =========================================================================================================
    // Blood
    // =========================================================================================================

    private static void SyncBlood(Entity e, ref FluidContainersComponent f, FluidContainer blood, float dt, bool dead)
    {
        float inStream = blood.Get(FluidContainersComponent.OxygenatedBlood) + blood.Get(FluidContainersComponent.DeoxygenatedBlood);
        if (!e.Has<CirculationComponent>())
        {
            // No circulation to follow (a body without a heart model): the blood keeps itself.
            return;
        }
        ref var circ = ref e.Get<CirculationComponent>();
        if (!circ.Initialized) return;

        if (circ.Blood < inStream - 1e-5f)
        {
            // Bleeding: the plasma carries everything in the bloodstream out with it.
            blood.RemoveShare(1f - circ.Blood / MathF.Max(1e-5f, inStream));
        }
        else if (circ.Blood > inStream + 1e-5f)
        {
            // Refilled from outside (a heal, a respawn): the new blood comes in oxygenated.
            blood.Add(FluidContainersComponent.OxygenatedBlood, circ.Blood - inStream);
        }

        if (!dead && circ.Blood < circ.MaxBlood)
        {
            float want = MathF.Min(f.BloodRegenRate * dt, circ.MaxBlood - circ.Blood);
            float water = blood.Get(FluidContainersComponent.Water), food = blood.Get(FluidContainersComponent.Nutrients);
            // Made from water and nutrients as far as they go; the rest at the reserve rate.
            float fromSupply = want;
            if (f.WaterPerBlood > 0f) fromSupply = MathF.Min(fromSupply, water / f.WaterPerBlood);
            if (f.NutrientsPerBlood > 0f) fromSupply = MathF.Min(fromSupply, food / f.NutrientsPerBlood);
            fromSupply = MathF.Max(0f, fromSupply);
            float made = fromSupply + (want - fromSupply) * Math.Clamp(f.ReserveRegenShare, 0f, 1f);
            blood.Add(FluidContainersComponent.Water, -fromSupply * f.WaterPerBlood);
            blood.Add(FluidContainersComponent.Nutrients, -fromSupply * f.NutrientsPerBlood);
            blood.Add(FluidContainersComponent.DeoxygenatedBlood, made);
            circ.Blood = MathF.Min(circ.MaxBlood, circ.Blood + made);
            f.LastRegen = made;
        }

        // The lungs load it and the tissues use it: the oxygenated share follows the blood's oxygen.
        float total = blood.Get(FluidContainersComponent.OxygenatedBlood) + blood.Get(FluidContainersComponent.DeoxygenatedBlood);
        float oxygen = dead ? 0f : Math.Clamp(circ.Oxygen, 0f, 1f);
        blood.Contents.Remove(FluidContainersComponent.OxygenatedBlood);
        blood.Contents.Remove(FluidContainersComponent.DeoxygenatedBlood);
        blood.Add(FluidContainersComponent.OxygenatedBlood, total * oxygen);
        blood.Add(FluidContainersComponent.DeoxygenatedBlood, total * (1f - oxygen));
    }

    private void Heal(Entity e, ref FluidContainersComponent f, FluidContainer blood, float dt)
    {
        float food = blood.Get(FluidContainersComponent.Nutrients);
        if (food <= 0f || f.NutrientHealRate <= 0f) return;
        float oxygen = e.Has<CirculationComponent>() ? Math.Clamp(e.Get<CirculationComponent>().Oxygen, 0f, 1f) : 1f;
        float budget = f.NutrientHealRate * dt * oxygen;
        if (f.NutrientsPerHeal > 0f) budget = MathF.Min(budget, food / f.NutrientsPerHeal);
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
            var c = o.Get<OrganComponent>();
            if (!c.Destroyed && c.Health < c.MaxHealth) hurt++;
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
            ref var c = ref o.Get<OrganComponent>();
            if (c.Destroyed || c.Health >= c.MaxHealth) continue;
            float add = MathF.Min(each, c.MaxHealth - c.Health);
            c.Health += add;
            healed += add;
        }
        blood.Add(FluidContainersComponent.Nutrients, -healed * f.NutrientsPerHeal);
        f.LastHealed = healed;
    }

    private static float HealLimb(ref float damage, float amount)
    {
        if (damage <= 0f) return 0f;
        float h = MathF.Min(damage, amount);
        damage -= h;
        return h;
    }

    // =========================================================================================================
    // Helpers
    // =========================================================================================================

    private static IReadOnlyList<Entity> Organs(Entity e) =>
        e.Has<BodyComponent>() ? (IReadOnlyList<Entity>?)e.Get<BodyComponent>().OrganEntities ?? Array.Empty<Entity>() : Array.Empty<Entity>();

    /// <summary>Average function of the body's organs of a kind (1 when it has none).</summary>
    private static float OrganFunction(Entity e, OrganKind kind)
    {
        float sum = 0f; int n = 0;
        foreach (var o in Organs(e))
        {
            if (!SkeletonHierarchy.IsAlive(o) || !o.Has<OrganComponent>()) continue;
            var c = o.Get<OrganComponent>();
            if (c.Kind != kind) continue;
            sum += c.Function; n++;
        }
        return n == 0 ? 1f : sum / n;
    }

    private static void Init(ref FluidContainersComponent f)
    {
        if (f.Live != null) return;
        f.Live = new List<FluidContainer>();
        foreach (var def in f.Containers ?? new List<FluidContainerDefinition>())
        {
            var c = new FluidContainer { Id = def.Id, Definition = def };
            c.Reset();
            f.Live.Add(c);
        }
    }

    /// <summary>The body's live container called <paramref name="id"/> (made on first use), or null.</summary>
    public FluidContainer? Container(Entity e, string id)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<FluidContainersComponent>()) return null;
        ref var f = ref e.Get<FluidContainersComponent>();
        Init(ref f);
        return f.Get(id);
    }

    /// <summary>Puts every container back to what it started with (respawn, editor reset, <c>body heal</c>).</summary>
    public void Restore(Entity e)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<FluidContainersComponent>()) return;
        ref var f = ref e.Get<FluidContainersComponent>();
        Init(ref f);
        foreach (var c in f.Live!) c.Reset();
        f.TickTimer = 0f;
    }
}

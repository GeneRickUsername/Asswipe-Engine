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
/// </list>
/// That is all it does: it is containers only. After each tick it raises <see cref="FluidTickEvent"/> on the entity, and
/// BodyFluidSystem does the body's part (the bloodstream, the fluids' effects) on the components the entity has.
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

        // The rest is up to what else the entity is (a body: BodyFluidSystem).
        var ev = new FluidTickEvent(dt, dead);
        RaiseLocalEvent(e, ref ev);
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
    // Helpers
    // =========================================================================================================

    internal static IReadOnlyList<Entity> Organs(Entity e) =>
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

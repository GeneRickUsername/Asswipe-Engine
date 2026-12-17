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
/// <item><b>Leaks</b>: a container asks the entity it is attached to how whole it is (<see cref="FluidContainerIntegrityEvent"/>;
/// an organ answers with its function) and, breached, leaks into its <c>leakInto</c> container (the stomach into the
/// bloodstream), where the leaked fluids' own effects do the rest (acid hurts and eats at the organs).</item>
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
            Leak(ref f, c, dt);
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

    /// <summary>
    /// A breached container leaks a share of everything in it into its <c>leakInto</c> container (what doesn't fit, and
    /// everything when it has none, leaves the body). How breached it is comes from the entity it is attached to.
    /// </summary>
    private void Leak(ref FluidContainersComponent f, FluidContainer c, float dt)
    {
        c.Integrity = 1f;
        if (c.Attached != Entity.Null && SkeletonHierarchy.IsAlive(c.Attached))
        {
            var ev = new FluidContainerIntegrityEvent(c);
            RaiseLocalEvent(c.Attached, ref ev);
            c.Integrity = Math.Clamp(ev.Integrity, 0f, 1f);
        }
        var def = c.Definition;
        if (def.LeakRate <= 0f || c.Integrity >= 0.999f) return;
        float share = Math.Clamp(def.LeakRate * (1f - c.Integrity) * dt, 0f, 1f);
        var into = string.IsNullOrEmpty(def.LeakInto) ? null : f.Get(def.LeakInto);
        if (into == c) into = null;
        _keys.Clear();
        _keys.AddRange(c.Contents.Keys);
        foreach (var id in _keys)
        {
            float lost = -c.Add(id, -c.Get(id) * share);
            if (into == null) continue;
            float room = into.Capacity - into.Volume;
            if (room > 0f) into.Add(id, MathF.Min(room, lost));
        }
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

    /// <summary>The entity's live containers (made on first use; empty without a <see cref="FluidContainersComponent"/>).</summary>
    public IReadOnlyList<FluidContainer> Containers(Entity e)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<FluidContainersComponent>()) return Array.Empty<FluidContainer>();
        ref var f = ref e.Get<FluidContainersComponent>();
        Init(ref f);
        return f.Live!;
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

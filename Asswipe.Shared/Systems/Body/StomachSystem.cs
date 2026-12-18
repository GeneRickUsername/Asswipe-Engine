using Arch.Core.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Systems.Body;

/// <summary>
/// The stomach (<see cref="StomachComponent"/>), on each <see cref="FluidTickEvent"/> while the body is alive:
/// <list type="number">
/// <item><b>Breaks down</b> the chemicals in it: a fluid with <c>digestsInto</c> turns into that fluid (nutrients) in the
/// stomach, <see cref="StomachComponent.DigestRate"/> of it per second.</item>
/// <item><b>Pumps</b> what the body takes up (fluids marked <c>absorbable</c>: water, nutrients) from the stomach into the
/// bloodstream, <see cref="StomachComponent.PumpRate"/> of it per second, as far as the bloodstream has room.</item>
/// </list>
/// Both go as fast as the Stomach organ works (<see cref="OrganWork.Efficiency"/>: a hurt stomach is slow, a destroyed one
/// does nothing). Hydrochloric acid is not absorbable and is not digestible: it stays inside, and leaves only through a
/// breach (FluidSystem leaks a hurt stomach into the blood). No eating logic yet.
/// </summary>
public sealed class StomachSystem : EntitySystem
{
    private readonly List<string> _keys = new();

    [Event]
    private void OnFluidTick(Entity<FluidContainersComponent> ent, ref FluidTickEvent ev)
    {
        if (ev.Dead || !ent.Owner.Has<StomachComponent>()) return;
        var stomach = ent.Owner.Get<StomachComponent>();
        var from = ent.Comp.Get(stomach.Container);
        var into = ent.Comp.Get(stomach.Into);
        if (from == null || from.Contents.Count == 0) return;
        float work = OrganWork.Efficiency(ent.Owner, OrganKind.Stomach, out _);
        if (work <= 0f) return;
        Work(from, into, stomach, work, ev.Dt);
    }

    /// <summary>One tick of the stomach's work on <paramref name="from"/> (tests call it directly).</summary>
    public void Work(FluidContainer from, FluidContainer? into, in StomachComponent stomach, float work, float dt)
    {
        _keys.Clear();
        _keys.AddRange(from.Contents.Keys);
        foreach (var id in _keys)
        {
            if (Proto.TryIndex<FluidPrototype>(id) is not { } fluid) continue;
            float have = from.Get(id);
            if (have <= 0f) continue;
            if (!string.IsNullOrEmpty(fluid.DigestsInto))
            {
                float gone = -from.Add(id, -have * Math.Clamp(stomach.DigestRate * work * dt, 0f, 1f));
                from.Add(fluid.DigestsInto, gone);
            }
        }

        if (into == null || into == from) return;
        _keys.Clear();
        _keys.AddRange(from.Contents.Keys);
        foreach (var id in _keys)
        {
            if (Proto.TryIndex<FluidPrototype>(id) is not { Absorbable: true }) continue;
            float room = into.Capacity - into.Volume;
            if (room <= 0f) return;
            float moved = -from.Add(id, -MathF.Min(room, from.Get(id) * Math.Clamp(stomach.PumpRate * work * dt, 0f, 1f)));
            into.Add(id, moved);
        }
    }
}

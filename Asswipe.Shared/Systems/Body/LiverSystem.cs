using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Systems.Body;

/// <summary>
/// The liver (<see cref="LiverComponent"/>), on each <see cref="FluidTickEvent"/> while the body is alive: filters the
/// toxins (fluids marked <c>toxin</c>) out of the bloodstream, <see cref="LiverComponent.FilterRate"/> of each per second,
/// as fast as the Liver organ works (<see cref="OrganWork.Efficiency"/>). A hurt liver leaves them in the blood, where their
/// own effects keep hurting. What it filters goes to the urinary system once there is one; until then it is spilled out of
/// the body from the liver like blood from a wound (<see cref="FluidSpillEvent"/>), and shows with the fluid's own look.
/// </summary>
public sealed class LiverSystem : EntitySystem
{
    private readonly List<string> _keys = new();

    /// <summary>Litres filtered and spilled so far (tests).</summary>
    public float Filtered { get; private set; }

    [Event]
    private void OnFluidTick(Entity<FluidContainersComponent> ent, ref FluidTickEvent ev)
    {
        if (ev.Dead || !ent.Owner.Has<LiverComponent>()) return;
        var liver = ent.Owner.Get<LiverComponent>();
        var blood = ent.Comp.Get(liver.Container);
        if (blood == null || blood.Contents.Count == 0) return;
        float work = OrganWork.Efficiency(ent.Owner, OrganKind.Liver, out var organ);
        if (work <= 0f) return;

        var bladder = ent.Comp.Get(FluidContainersComponent.Bladder);
        _keys.Clear();
        _keys.AddRange(blood.Contents.Keys);
        foreach (var id in _keys)
        {
            if (Proto.TryIndex<FluidPrototype>(id) is not { Toxin: true }) continue;
            float litres = -blood.Add(id, -blood.Get(id) * Math.Clamp(liver.FilterRate * work * ev.Dt, 0f, 1f));
            if (litres <= 0f) continue;
            Filtered += litres;
            // Route filtered toxins into the Bladder container instead of squirting particles out of an intact torso.
            if (bladder != null)
            {
                float room = MathF.Max(0f, bladder.Capacity - bladder.Volume);
                if (room > 0f) bladder.Add(id, MathF.Min(litres, room));
            }
        }
    }
}

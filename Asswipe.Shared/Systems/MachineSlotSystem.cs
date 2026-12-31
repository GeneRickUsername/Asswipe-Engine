using Arch.Core.Extensions;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;

namespace Asswipe.Shared.Systems;

/// <summary>
/// Readers: a pressed <see cref="MachineSlotComponent"/> looks for its token in the operator's hands. Hands live on the
/// client only, so for now a reader works offline; a dedicated server never accepts one.
/// </summary>
public sealed class MachineSlotSystem : EntitySystem
{
    /// <summary>How long (s) an accepted token holds the reader's net high: a few board ticks.</summary>
    private const float Pulse = 0.2f;

    public override void RegisterSystem() { }

    [Event]
    private void OnPressed(Entity<MachineSlotComponent> ent, ref ControlPressedEvent ev)
    {
        if (!ent.Owner.Has<MachineControlComponent>()) return;
        var machine = ent.Owner.Get<MachineControlComponent>().Machine;
        if (machine == Entity.Null || !machine.IsAlive() || !machine.Has<MachineComponent>()) return;
        if (!Holds(machine.Get<MachineComponent>().Operator, ent.Comp.Accepts)) return;
        ent.Owner.Get<MachineSlotComponent>().Remaining = Pulse;
    }

    /// <summary>Whether either hand of <paramref name="who"/> holds a token of <paramref name="kind"/>.</summary>
    public static bool Holds(Entity who, string kind)
    {
        if (who == Entity.Null || !who.IsAlive() || !who.Has<HandsComponent>()) return false;
        foreach (var hand in who.Get<HandsComponent>().Hands ?? [])
        {
            if (!hand.IsAlive() || !hand.Has<HandComponent>()) continue;
            var held = hand.Get<HandComponent>().Held;
            if (held != Entity.Null && held.IsAlive() && held.Has<TokenComponent>() && held.Get<TokenComponent>().Kind == kind) return true;
        }
        return false;
    }
}

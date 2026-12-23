using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Hands;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;

namespace Asswipe.Client.Systems.Machines;

/// <summary>Feeds the metal in the operator's hands to a chip printer when its hopper is pressed, as much as fits. Offline only, like boards.</summary>
public sealed class HopperSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    [Event]
    public void OnPressed(Entity<HopperComponent> hopper, ref ControlPressedEvent ev)
    {
        if (_network.IsConnected || !hopper.Owner.Has<MachineControlComponent>()) return;
        var machine = hopper.Owner.Get<MachineControlComponent>().Machine;
        if (machine != Entity.Null && machine.IsAlive() && machine.Has<ChipPrinterComponent>()) Feed(machine.Get<MachineComponent>().Operator, machine);
    }

    public void Feed(Entity who, Entity machine)
    {
        if (who == Entity.Null || !who.IsAlive() || !who.Has<HandsComponent>()) return;
        ref var printer = ref machine.Get<ChipPrinterComponent>();
        foreach (var hand in HandsSystem.All(who))
        {
            var held = HandsSystem.Held(hand);
            if (held == Entity.Null || !held.IsAlive() || !held.Has<BuildMaterialComponent>() || held.Get<BuildMaterialComponent>().Material != printer.Material) continue;
            int count = held.Get<BuildMaterialComponent>().Count, fed = Math.Min(count, printer.Most - printer.Metal);
            if (fed <= 0) continue;
            if (fed < count) held.Get<BuildMaterialComponent>().Count = count - fed;
            else if (_hands.LetGo(who, held)) DespawnEntity(held);
            else continue;
            printer.Metal += fed;
        }
    }
}

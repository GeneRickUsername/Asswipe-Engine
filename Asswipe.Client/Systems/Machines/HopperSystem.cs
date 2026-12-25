using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Hands;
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
        ref var printer = ref machine.Get<ChipPrinterComponent>();
        printer.Metal += HandFeed.Take(this, _hands, who, printer.Material, printer.Most - printer.Metal);
    }
}

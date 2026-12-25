using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Hands;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Building;

namespace Asswipe.Client.Systems.Machines;

/// <summary>Puts the operator's coins in a <see cref="CoinHolderComponent"/> when it is pressed, or drops what is in it back out. Offline only, like boards.</summary>
public sealed class CoinSlotSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    /// <summary>Where returned coins come out, from the holder's handle in the machine's space (m).</summary>
    private static readonly Vector3 Out = new(0f, -0.05f, 0.08f);

    [Event]
    public void OnPressed(Entity<CoinHolderComponent> holder, ref ControlPressedEvent ev)
    {
        if (_network.IsConnected || !holder.Owner.Has<MachineControlComponent>()) return;
        var machine = holder.Owner.Get<MachineControlComponent>().Machine;
        if (machine != Entity.Null && machine.IsAlive() && machine.Has<MachineComponent>()) Press(machine.Get<MachineComponent>().Operator, holder.Owner);
    }

    public void Press(Entity who, Entity holder)
    {
        var coins = holder.Get<CoinHolderComponent>();
        bool offered = HandFeed.Holds(who, coins.Material);
        int put = HandFeed.Take(this, _hands, who, coins.Material, coins.Most - coins.Coins);
        holder.Get<CoinHolderComponent>().Coins += put;
        if (offered || coins.Coins == 0) return;

        var control = holder.Get<MachineControlComponent>();
        holder.Get<CoinHolderComponent>().Coins = 0;
        _stock.Give(who, coins.Material, coins.Coins, MachineControlGeometry.ToWorld(control.Machine.Get<TransformComponent>(), control.Handle + Out));
    }
}

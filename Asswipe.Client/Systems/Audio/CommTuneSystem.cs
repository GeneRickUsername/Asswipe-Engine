using Arch.Core.Extensions;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Shared.Components.Audio;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Audio;
using LiteNetLib;

namespace Asswipe.Client.Systems.Audio;

/// <summary>Has the player step through the channels of the comm unit they wear.</summary>
public sealed class CommTuneSystem : EntitySystem
{
    [Dependency] private CommSystem _comms = default!;
    [Dependency] private AltClickSystem _player = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>The channel the player is on, 0 when it is off, and null without a unit.</summary>
    public int? Channel => _player.LocalPlayer() is var body && body != Entity.Null && _comms.Worn(body) is var unit && unit != Entity.Null
        ? unit.Get<CommUnitComponent>().Channel : null;

    public override void Update(float deltaTime)
    {
        if (!InputActions.IsPressed(GameAction.CommChannel) || Channel is not { } now) return;
        int next = (now + 1) % (_comms.Rules.Channels + 1);
        if (!_network.IsConnected) _comms.Tune(_player.LocalPlayer(), next);
        else if (_network.Connection.ServerPeer is { } server) Core.NetworkMessageManager.SendMessage(server, new CommChannelMessage { Channel = (byte)next }, DeliveryMethod.ReliableOrdered);
    }
}

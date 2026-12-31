using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Client.Systems.Networking;

/// <summary>Tells the server when the body this player is in dies or is revived.</summary>
public sealed class BodyStateReportSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkPlayerSystem _player = default!;

    [Event]
    public void OnDied(Entity body, ref BodyDiedEvent ev) => Report(body, dead: true, ev.Cause);

    [Event]
    public void OnRevived(Entity body, ref BodyRevivedEvent ev) => Report(body, dead: false, string.Empty);

    private void Report(Entity body, bool dead, string cause)
    {
        if (body != _player.LocalPlayer || _player.AssignedNetId == 0 || _network.Connection.ServerPeer is not { } server) return;
        Core.NetworkMessageManager.SendMessage(server,
            new BodyStateMessage { BodyNetId = _player.AssignedNetId, Dead = dead, Cause = cause }, DeliveryMethod.ReliableOrdered);
    }
}

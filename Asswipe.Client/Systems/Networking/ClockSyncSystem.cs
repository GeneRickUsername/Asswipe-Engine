using Asswipe.Client.Services;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Client.Systems.Networking;

/// <summary>Keeps this client's estimate of the server's time (<see cref="Asswipe.Shared.Network.NetworkClock"/>) while connected.</summary>
public sealed class ClockSyncSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;

    /// <summary>Seconds between requests: quick until the first answers are in.</summary>
    private const float Interval = 2f, FirstInterval = 0.1f;
    private const int FirstRequests = 8;

    private float _wait;
    private int _sent;
    private bool _connected;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<ClockReplyMessage>((_, reply) =>
    {
        var messages = Core.NetworkMessageManager;
        messages.Clock.RollSeed = reply.RollSeed;
        messages.Clock.Synchronize(reply.Sent, messages.Clock.Local, messages.SentAt);
    });

    public override void Update(float deltaTime)
    {
        if (_connected != _network.IsConnected)
        {
            _connected = _network.IsConnected;
            _wait = 0f;
            _sent = 0;
            Core.NetworkMessageManager.Clock.Reset();
        }
        if (!_connected || _network.Connection.ServerPeer is not { } server || (_wait -= deltaTime) > 0f) return;
        _wait = ++_sent < FirstRequests ? FirstInterval : Interval;
        Core.NetworkMessageManager.SendMessage(server, new ClockRequestMessage { Sent = Core.NetworkMessageManager.Clock.Local }, DeliveryMethod.Unreliable);
    }
}

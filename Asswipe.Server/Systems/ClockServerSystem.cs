using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Picks the seed of shared rolls and tells clients the server's time when they ask.</summary>
public sealed class ClockServerSystem : EntitySystem
{
    public override void RegisterSystem()
    {
        var messages = Core.NetworkMessageManager;
        messages.Clock.RollSeed = (uint)Random.Shared.NextInt64(1, 1L + uint.MaxValue);
        messages.Subscribe<ClockRequestMessage>((peer, request) =>
        {
            if (peer != null)
                messages.SendMessage(peer, new ClockReplyMessage { Sent = request.Sent, RollSeed = messages.Clock.RollSeed }, DeliveryMethod.Unreliable);
        });
    }
}

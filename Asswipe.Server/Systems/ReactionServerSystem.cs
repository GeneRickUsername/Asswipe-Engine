using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Events.Reactions;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Tells clients about reactions in rooms, for what they do to bodies.</summary>
public sealed class ReactionServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;

    [Event]
    public void OnReaction(Entity<BlockGridComponent> ent, ref ReactionEvent ev)
    {
        var id = GetNetEntity(ent.Owner);
        var message = new ReactionMessage
        {
            GridNetId = id.Id, X = ev.Cell.X, Y = ev.Cell.Y, Z = ev.Cell.Z,
            Reaction = ev.Reaction, Seconds = ev.Seconds, Temperature = ev.Temperature, Pressure = ev.Pressure,
        };
        foreach (var session in _net.ActiveSessions)
            if (session.VisibleEntities.Contains(id.Id)) Core.NetworkMessageManager.SendMessage(session.Peer, message, DeliveryMethod.ReliableOrdered);
    }
}

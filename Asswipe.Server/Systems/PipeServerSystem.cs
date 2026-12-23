using Asswipe.Shared.Components.Pipes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Events.Pipes;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Tells clients about each pipe part that changes on a grid they already have.</summary>
public sealed class PipeServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;

    [Event]
    public void OnPipeChanged(Entity<PipeGridComponent> ent, ref PipeChangedEvent ev)
    {
        var id = GetNetEntity(ent.Owner);
        var part = ev.Part;
        var message = new PipeChangedMessage
        {
            GridNetId = id.Id, X = part.X, Y = part.Y, Z = part.Z, Part = ev.Gone ? string.Empty : part.Part,
            Carries = (byte)part.Carries, Ends = part.Ends, Facing = (byte)part.Facing, On = part.On,
        };
        foreach (var session in _net.ActiveSessions)
            if (session.VisibleEntities.Contains(id.Id)) Core.NetworkMessageManager.SendMessage(session.Peer, message, DeliveryMethod.ReliableOrdered);
    }
}

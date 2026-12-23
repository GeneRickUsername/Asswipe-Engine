using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Events.Blocks;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Tells clients about each block that changes or gets damaged on a grid they already have.</summary>
public sealed class BlockServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;

    [Event]
    public void OnBlockChanged(Entity<BlockGridComponent> ent, ref BlockChangedEvent ev)
    {
        var id = GetNetEntity(ent.Owner);
        var message = new BlockChangedMessage
        {
            GridNetId = id.Id, X = ev.Cell.X, Y = ev.Cell.Y, Z = ev.Cell.Z,
            Block = ent.Comp.Grid.IdOf(ev.After), Facing = (byte)ev.After.Facing, Open = ev.After.Open,
            Detail = ent.Comp.Grid.DetailAt(ev.Cell),
        };
        // Whoever doesn't see the grid yet gets all of it, this change included, when it comes into view.
        foreach (var session in _net.ActiveSessions)
            if (session.VisibleEntities.Contains(id.Id)) Core.NetworkMessageManager.SendMessage(session.Peer, message, DeliveryMethod.ReliableOrdered);
    }

    [Event]
    public void OnBlockDamaged(Entity<BlockGridComponent> ent, ref BlockDamagedEvent ev)
    {
        var id = GetNetEntity(ent.Owner);
        var message = new BlockDamagedMessage { GridNetId = id.Id, X = ev.Cell.X, Y = ev.Cell.Y, Z = ev.Cell.Z, Integrity = ev.Integrity };
        foreach (var session in _net.ActiveSessions)
            if (session.VisibleEntities.Contains(id.Id)) Core.NetworkMessageManager.SendMessage(session.Peer, message, DeliveryMethod.ReliableOrdered);
    }
}

using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Cars;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Players who slide loose chairs and machines around (<see cref="DragSystem"/> checks whether they can).</summary>
public sealed class DragServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private DragSystem _drags = default!;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<DragMessage>(OnDrag);

    private void OnDrag(NetPeer? peer, DragMessage message)
    {
        var actor = _net.ActiveSessions.FirstOrDefault(s => s.Peer == peer)?.PlayerEntity ?? Entity.Null;
        if (!SkeletonHierarchy.IsAlive(actor)) return;
        if (message.Thing != 0 && _registry.TryGetEntity(new NetEntity(message.Thing), out var thing)) _drags.Drag(actor, thing, message.Grab, message.To);
        else _drags.Release(actor);
    }
}

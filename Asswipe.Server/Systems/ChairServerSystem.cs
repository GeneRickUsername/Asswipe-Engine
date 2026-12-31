using Asswipe.Shared.Engine;
using Asswipe.Shared.Furniture;
using Asswipe.Shared.Items;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Furniture;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Players who sit down and get up: checks that the chair is free and in reach.</summary>
public sealed class ChairServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private ChairSystem _chairs = default!;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<ChairUseMessage>(OnUse);

    private void OnUse(NetPeer? peer, ChairUseMessage message) =>
        Receive(_net.ActiveSessions.FirstOrDefault(s => s.Peer == peer)?.PlayerEntity ?? Entity.Null, message);

    /// <summary>Does what a player asks for, or gives back why not.</summary>
    public string? Receive(Entity actor, ChairUseMessage message)
    {
        if (!SkeletonHierarchy.IsAlive(actor)) return "nobody";
        if (message.Chair != 0)
            return _registry.TryGetEntity(new NetEntity(message.Chair), out var chair) ? _chairs.Sit(actor, chair, (float)ItemPlacements.ReachSlack) : "not a chair";
        if (ChairSystem.LimpOrDead(actor) && Chairs.Buckled(actor)) return "can't act";
        _chairs.GetUp(actor);
        return null;
    }
}

using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Blocks;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Players' doors: checks that the sender can act and the door is in reach, then opens or shuts it.</summary>
public sealed class DoorServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private DoorSystem _doors = default!;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<DoorUseMessage>(OnUse);

    private void OnUse(NetPeer? peer, DoorUseMessage message)
    {
        var actor = _net.ActiveSessions.FirstOrDefault(s => s.Peer == peer)?.PlayerEntity ?? Entity.Null;
        if (!SkeletonHierarchy.IsAlive(actor) || !actor.Has<TransformComponent>() || !ActRules.CanAct(actor)) return;
        if (!_registry.TryGetEntity(new NetEntity(message.GridNetId), out var grid) || !grid.IsAlive() || !grid.Has<BlockGridComponent>() || !grid.Has<TransformComponent>()) return;
        if (_doors.TryDoor(grid, message.Cell, out _) && _doors.InReach(actor, grid, message.Cell, (float)ItemPlacements.ReachSlack))
            _doors.Use(grid, message.Cell, message.Open);
    }
}

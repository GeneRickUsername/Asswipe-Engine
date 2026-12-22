using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Gives each ghost a body on the server, so other ghosts can see it and an admin's hands can hold things for everyone.</summary>
public sealed class GhostServerSystem : EntitySystem
{
    [Dependency] private ServerEntityManager _entities = default!;
    [Dependency] private ServerNetworkManager _network = default!;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<GhostPoseMessage>(OnPose);

    /// <summary>Makes the session's ghost where its view was. Returns the network ids of the ghost and of its bag (0 without one).</summary>
    public (uint Ghost, uint Bag) Spawn(ClientSession session, bool admin)
    {
        Remove(session);
        var view = GetEntity(session.CameraEntity);
        var ghost = Proto.SpawnFromPrototype("GhostBody");
        if (view.IsAlive() && view.Has<TransformComponent>()) ghost.Get<TransformComponent>().Position = view.Get<TransformComponent>().Position;
        ghost.Get<GhostBodyComponent>().Admin = admin;
        var id = _entities.RegisterReplicated(ghost);
        session.GhostEntity = ghost;
        session.CameraEntity = id;
        if (!admin) return (id.Id, 0);

        var bag = Proto.SpawnFromPrototype("AdminGhostBag");
        bag.Add(new ItemPlacementComponent { Kind = PlacementKind.Worn, Holder = ghost });
        return (id.Id, _entities.RegisterReplicated(bag).Id);
    }

    /// <summary>The ghost goes; what it held or carried falls (ItemServerSystem).</summary>
    public void Remove(ClientSession session)
    {
        var ghost = session.GhostEntity;
        session.GhostEntity = Entity.Null;
        if (SkeletonHierarchy.IsAlive(ghost)) _entities.DespawnReplicated(this, ghost);
    }

    private void OnPose(NetPeer? peer, GhostPoseMessage pose)
    {
        if (_network.ActiveSessions.FirstOrDefault(s => s.Peer == peer) is not { } session || !SkeletonHierarchy.IsAlive(session.GhostEntity) || !pose.IsFinite) return;
        ref var transform = ref session.GhostEntity.Get<TransformComponent>();
        transform.Position = pose.Position;
        transform.Rotation = Quaternion.Normalize(pose.Rotation);
        transform.WorldMatrix = transform.LocalMatrix;
        Dirty<TransformComponent>(session.GhostEntity);
    }
}

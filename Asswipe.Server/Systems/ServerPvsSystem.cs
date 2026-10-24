using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Components.Network;
using Asswipe.Shared.Engine.Network;
using Asswipe.Shared.Pipelines;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Server.Systems;

public sealed class ServerPvsSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    private Query<TransformComponent, NetworkIdComponent, ReplicatedTag> _replicatedQuery = default!;
    private const float PvsViewRadius = 5000.0f; // 5km visibility radius
    
    private readonly NetDataWriter _writer = new();

    public override void RegisterSystem()
    {
        _replicatedQuery = World.Query<TransformComponent, NetworkIdComponent, ReplicatedTag>();

        World.System("ServerPvsSystem")
            .Kind<PrePhysicsPipeline>()
            .Run((Iter it) =>
            {
                // Iterate over all connected client sessions (pseudo-code collection)
                foreach (var session in _net.ActiveSessions)
                {
                    var camEnt = GetEntity(session.CameraEntity);
                    if (!camEnt.IsAlive())
                        continue;
                    
                    var entity = session.CameraEntity;
                    ref var camTransform = ref camEnt.GetMut<TransformComponent>();
                    Vector3 camPos = camTransform.Position.ToFloat();

                    session.VisibleEntities.Clear();
                    _writer.Reset();

                    // Write a packet header or entity count
                    _writer.Put((byte)PacketType.WorldStateSync);

                    int countOffset = _writer.Length;
                    ushort replicatedCount = 0;
                    _writer.Put((ushort)0); // Placeholder for count

                    // Instead of writing a placeholder and trying to patch it, collect first:
                    List<(uint Id, Vector3 Pos)> visibleList = new();

                    _replicatedQuery.Each((Entity e, ref TransformComponent transform, ref NetworkIdComponent netId, ref ReplicatedTag tag) =>
                    {
                        Vector3 entPos = transform.Position.ToFloat();
                        if (Vector3.DistanceSquared(camPos, entPos) <= (PvsViewRadius * PvsViewRadius))
                        {
                            visibleList.Add((netId.NetId.Id, entPos));
                        }
                    });

                    // Now write actual count and data cleanly
                    _writer.Put((byte)PacketType.WorldStateSync);
                    _writer.Put((ushort)visibleList.Count);

                    foreach (var item in visibleList)
                    {
                        _writer.Put(item.Id);
                        _writer.Put(item.Pos.X);
                        _writer.Put(item.Pos.Y);
                        _writer.Put(item.Pos.Z);
                    }

                    session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.Unreliable);
                }
            });
    }
}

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
                foreach (var session in _net.ActiveSessions)
                {
                    var camEnt = GetEntity(session.CameraEntity);
                    if (!camEnt.IsAlive()) continue;

                    ref var camTransform = ref camEnt.GetMut<TransformComponent>();
                    Vector3 camPos = camTransform.Position.ToFloat();

                    _writer.Reset();
                    _writer.Put((byte)PacketType.WorldStateSync);

                    // Collect visible entities in range
                    List<(uint Id, Vector3 Pos)> visibleList = new();

                    _replicatedQuery.Each((Entity e, ref TransformComponent transform, ref NetworkIdComponent netId, ref ReplicatedTag tag) =>
                    {
                        Vector3 entPos = transform.Position.ToFloat();
                        if (Vector3.DistanceSquared(camPos, entPos) <= (PvsViewRadius * PvsViewRadius))
                        {
                            visibleList.Add((netId.NetId.Id, entPos));
                        }
                    });

                    // Write the count and payload once cleanly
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
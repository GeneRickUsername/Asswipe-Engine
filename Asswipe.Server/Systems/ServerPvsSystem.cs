using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Server.Network;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Components.Network;
using Asswipe.Shared.Pipelines;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Server.Systems;
/*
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
                    if (!session.CameraEntity.IsAlive()) continue;
                    ref var camTransform = ref session.CameraEntity.Get<TransformComponent>();
                    Vector3 camPos = camTransform.Position.ToFloat();

                    session.VisibleEntities.Clear();
                    _writer.Reset();

                    // Write a packet header or entity count
                    _writer.Put((byte)PacketType.WorldStateSync);

                    int countOffset = _writer.Length;
                    ushort replicatedCount = 0;
                    _writer.Put((ushort)0); // Placeholder for count

                    _replicatedQuery.Each((Entity e, ref TransformComponent transform, ref NetworkIdComponent netId, ref ReplicatedTag tag) =>
                    {
                        Vector3 entPos = transform.Position.ToFloat();
                        if (Vector3.DistanceSquared(camPos, entPos) <= (PvsViewRadius * PvsViewRadius))
                        {
                            session.VisibleEntities.Add(netId.NetId);

                            // Pack the canonical NetEntity ID so clients know who this is
                            _writer.Put(netId.NetId.Id);
                            _writer.Put(entPos.X);
                            _writer.Put(entPos.Y);
                            _writer.Put(entPos.Z);
                            replicatedCount++;
                        }
                    });

                    // Go back and write the actual count of entities in this PVS packet
                    // (LiteNetLib doesn't have an inline patch, so you can write count first if structured, 
                    // or write array length beforehand).

                    session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.Unreliable);
                }
            });
    }
}
*/

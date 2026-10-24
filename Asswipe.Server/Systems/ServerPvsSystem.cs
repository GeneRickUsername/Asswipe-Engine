using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Components.Network;
using Asswipe.Shared.Network;
using Asswipe.Shared.Pipelines;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Server.Systems;

public sealed class ServerPvsSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    private Query<TransformComponent, NetworkIdComponent> _replicatedQuery = default!;
    private const float PvsViewRadius = 5000.0f; // 5km visibility radius

    private readonly NetDataWriter _writer = new();

    public override void RegisterSystem()
    {
        _replicatedQuery = World.QueryBuilder<TransformComponent, NetworkIdComponent>().With<ReplicatedTag>().Build();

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

                    // 1. Gather all currently visible entities in range this tick
                    HashSet<uint> currentTickVisible = new();
                    List<(Entity Entity, uint NetId, Vector3 Pos)> enteringEntities = new();
                    List<(uint NetId, Vector3 Pos)> updatingEntities = new();

                    _replicatedQuery.Each((Entity e, ref TransformComponent transform, ref NetworkIdComponent netId) =>
                    {
                        Vector3 entPos = transform.Position.ToFloat();
                        if (Vector3.DistanceSquared(camPos, entPos) <= (PvsViewRadius * PvsViewRadius))
                        {
                            uint id = netId.NetId.Id;
                            currentTickVisible.Add(id);

                            if (!session.VisibleEntities.Contains(id))
                            {
                                // ENTERED VIEW: Needs a full spawn packet with all components!
                                enteringEntities.Add((e, id, entPos));
                            }
                            else
                            {
                                // STAYED IN VIEW: Just needs a position/state update packet
                                updatingEntities.Add((id, entPos));
                            }
                        }
                    });

                    // 2. Determine entities that LEFT view
                    List<uint> leavingEntities = new();
                    foreach (var oldId in session.VisibleEntities)
                    {
                        if (!currentTickVisible.Contains(oldId))
                        {
                            leavingEntities.Add(oldId);
                        }
                    }

                    // --- SEND PACKETS ---

                    // A. Handle Entering Entities (Full Spawn + All Components)
                    if (enteringEntities.Count > 0)
                    {
                        _writer.Reset();
                        _writer.Put((byte)PacketType.EntitySpawnSync); // Define your opcode
                        _writer.Put((ushort)enteringEntities.Count);

                        foreach (var item in enteringEntities)
                        {
                            _writer.Put(item.NetId);
                            _writer.Put(item.Pos.X);
                            _writer.Put(item.Pos.Y);
                            _writer.Put(item.Pos.Z);

                            // Loop and serialize all components attached to this entity!
                            SerializeEntityComponents(item.Entity, _writer);
                        }

                        session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.ReliableOrdered);
                    }

                    // B. Handle Updating Entities (Standard lightweight PVS position update)
                    if (updatingEntities.Count > 0)
                    {
                        _writer.Reset();
                        _writer.Put((byte)PacketType.WorldStateSync);
                        _writer.Put((ushort)updatingEntities.Count);

                        foreach (var item in updatingEntities)
                        {
                            _writer.Put(item.NetId);
                            _writer.Put(item.Pos.X);
                            _writer.Put(item.Pos.Y);
                            _writer.Put(item.Pos.Z);
                        }

                        session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.Unreliable);
                    }

                    // C. Handle Leaving Entities (Despawn)
                    if (leavingEntities.Count > 0)
                    {
                        _writer.Reset();
                        _writer.Put((byte)PacketType.EntityDespawnSync);
                        _writer.Put((ushort)leavingEntities.Count);

                        foreach (var id in leavingEntities)
                        {
                            _writer.Put(id);
                        }

                        session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.ReliableOrdered);
                    }

                    // Update session tracking cache
                    session.VisibleEntities.Clear();
                    foreach (var id in currentTickVisible)
                    {
                        session.VisibleEntities.Add(id);
                    }
                }
            });
    }

    private void SerializeEntityComponents(Entity entity, NetDataWriter writer)
    {
        // Query/loop over all components on the entity (explained below)
        var componentTypes = EntityComponentHelper.GetReplicatedComponentTypes();

        // Write how many components this entity has attached
        ushort compCountWrittenOffset = (ushort)writer.Length;
        ushort activeComponentCount = 0;
        writer.Put((ushort)0); // Placeholder count

        foreach (var compType in componentTypes)
        {
            // Check if this entity has the component using reflection or helper method
            if (EntityComponentHelper.HasComponentDynamic(entity, compType))
            {
                // Write component identifier/opcode or type hash
                writer.Put(compType.FullName ?? string.Empty);

                // Serialize the component data (e.g., via reflection or a custom IComponentSerializer)
                EntityComponentHelper.SerializeComponentDynamic(entity, compType, writer);
                activeComponentCount++;
            }
        }

        // Backpatch or handle component count if necessary, or stream it cleanly
    }
}
using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Pipelines;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Server.Systems;

public sealed class ServerPvsSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private NetworkDirtyManager _dirty = default!;

    // Query any entity that has a NetworkIdComponent and TransformComponent (used for distance/PVS check)
    private Query<TransformComponent, NetworkIdComponent> _pvsQuery = default!;
    private const float PvsViewRadius = 5000.0f; // 5km visibility radius

    private readonly NetDataWriter _writer = new();

    public override void RegisterSystem()
    {
        _pvsQuery = World.QueryBuilder<TransformComponent, NetworkIdComponent>()
            .With<ReplicatedTag>()
            .Build();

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

                    HashSet<uint> currentTickVisible = new();
                    List<Entity> enteringEntities = new();
                    List<Entity> updatingEntities = new();

                    // 1. Evaluate PVS Range for all replicated entities
                    _pvsQuery.Each((Entity e, ref TransformComponent transform, ref NetworkIdComponent netId) =>
                    {
                        Vector3 entPos = transform.Position.ToFloat();
                        bool global = e.Has<PlanetComponent>();
                        if (Vector3.DistanceSquared(camPos, entPos) > (PvsViewRadius * PvsViewRadius) && !global)
                            return;

                        uint id = netId.NetId.Id;
                        currentTickVisible.Add(id);

                        if (!session.VisibleEntities.Contains(id))
                        {
                            // ENTERED VIEW: Needs a full spawn packet with all components
                            enteringEntities.Add(e);
                        }
                        else
                        {
                            // STAYED IN VIEW: Check if any component on this entity was marked dirty this tick
                            if (HasAnyDirtyComponent(e))
                            {
                                updatingEntities.Add(e);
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

                    // A. Entering View (Full Entity Spawn + All Components)
                    if (enteringEntities.Count > 0)
                    {
                        _writer.Reset();
                        _writer.Put((byte)PacketType.EntitySpawnSync);
                        _writer.Put((ushort)enteringEntities.Count);

                        foreach (var entity in enteringEntities)
                        {
                            ref readonly var netId = ref entity.Get<NetworkIdComponent>();
                            _writer.Put(netId.NetId.Id);

                            // Serialize ALL components attached to this entity
                            SerializeAllComponents(entity, _writer);
                        }

                        session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.ReliableOrdered);
                    }

                    // B. Stayed in View & Modified (Incremental Component Updates)
                    if (updatingEntities.Count > 0)
                    {
                        _writer.Reset();
                        _writer.Put((byte)PacketType.WorldStateSync);
                        _writer.Put((ushort)updatingEntities.Count);

                        foreach (var entity in updatingEntities)
                        {
                            ref readonly var netId = ref entity.Get<NetworkIdComponent>();
                            _writer.Put(netId.NetId.Id);

                            // Serialize ONLY components that are dirty
                            SerializeDirtyComponents(entity, _writer);
                        }

                        session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.Unreliable);
                    }

                    // C. Left View (Despawn)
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

                // Clear dirty manager state at the end of the tick after all sessions have synced
                _dirty.ClearAll();
            });
    }

    private bool HasAnyDirtyComponent(Entity entity)
    {
        foreach (var compType in EntityComponentHelper.GetReplicatedComponentTypes())
        {
            if (_dirty.IsDirty(entity, compType))
                return true;
        }
        return false;
    }

    private void SerializeAllComponents(Entity entity, NetDataWriter writer)
    {
        var componentTypes = EntityComponentHelper.GetReplicatedComponentTypes();

        // 1. Count how many replicated components this entity actually has
        ushort activeComponentCount = 0;
        foreach (var compType in componentTypes)
        {
            if (EntityComponentHelper.HasComponentDynamic(entity, compType))
            {
                activeComponentCount++;
            }
        }

        // 2. Write the correct count
        writer.Put(activeComponentCount);

        // 3. Write the component type names and data
        foreach (var compType in componentTypes)
        {
            if (EntityComponentHelper.HasComponentDynamic(entity, compType))
            {
                writer.Put(compType.FullName ?? string.Empty);
                EntityComponentHelper.SerializeComponentDynamic(entity, compType, writer);
            }
        }
    }

    private void SerializeDirtyComponents(Entity entity, NetDataWriter writer)
    {
        var componentTypes = EntityComponentHelper.GetReplicatedComponentTypes();

        // 1. Count dirty components first
        ushort activeComponentCount = 0;
        foreach (var compType in componentTypes)
        {
            if (_dirty.IsDirty(entity, compType) && EntityComponentHelper.HasComponentDynamic(entity, compType))
            {
                activeComponentCount++;
            }
        }

        // 2. Write the correct count
        writer.Put(activeComponentCount);

        // 3. Write data
        foreach (var compType in componentTypes)
        {
            if (_dirty.IsDirty(entity, compType) && EntityComponentHelper.HasComponentDynamic(entity, compType))
            {
                writer.Put(compType.FullName ?? string.Empty);
                EntityComponentHelper.SerializeComponentDynamic(entity, compType, writer);
            }
        }
    }
}
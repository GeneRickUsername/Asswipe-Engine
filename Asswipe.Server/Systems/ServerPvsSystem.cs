using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Server.Systems;

public sealed class ServerPvsSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private NetworkDirtyManager _dirty = default!;

    // Arch: Use QueryDescription instead of QueryBuilder
    private readonly QueryDescription _pvsQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, NetworkIdComponent, ReplicatedTag>();

    private const float PvsViewRadius = 5000.0f; // 5km visibility radius
    private readonly NetDataWriter _writer = new();

    // Map to your Core execution phase (PrePhysics)
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
        // Arch queries are declarative and evaluated dynamically via world.Query
    }

    public override void Update(float deltaTime)
    {
        foreach (var session in _net.ActiveSessions)
        {
            var camEnt = GetEntity(session.CameraEntity);
            if (!camEnt.IsAlive())
                continue;

            // Arch: entity.Get<T>() returns a direct reference
            ref var camTransform = ref camEnt.Get<TransformComponent>();
            Vector3 camPos = camTransform.Position.ToFloat();

            HashSet<uint> currentTickVisible = new();
            List<Entity> enteringEntities = new();
            List<Entity> updatingEntities = new();

            // 1. Evaluate PVS Range for all replicated entities using Arch world.Query
            Core.World.Query(in _pvsQueryDesc, (Entity e, ref TransformComponent transform, ref NetworkIdComponent netId) =>
            {
                Vector3 entPos = transform.Position.ToFloat();
                bool global = Core.World.Has<PlanetComponent>(e); // Arch uses world.Has<T>(entity)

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

            // B. Stayed in View & Modified (Incremental Component Updates). Unreliable packets can't be fragmented by
            //    LiteNetLib, so split the update into as many packets as it takes to stay under the MTU.
            if (updatingEntities.Count > 0)
                SendWorldState(session, updatingEntities);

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
    }

    private readonly NetDataWriter _entityWriter = new();

    private void SendWorldState(ClientSession session, List<Entity> entities)
    {
        int max = session.Peer.GetMaxSinglePacketSize(DeliveryMethod.Unreliable);
        const int header = 1 + sizeof(ushort);
        int countPos = 0;
        ushort count = 0;

        void Begin()
        {
            _writer.Reset();
            _writer.Put((byte)PacketType.WorldStateSync);
            countPos = _writer.Length;
            _writer.Put((ushort)0);
            count = 0;
        }

        void Flush()
        {
            if (count == 0) return;
            // Patch the entity count written as a placeholder in Begin().
            _writer.Data[countPos] = (byte)count;
            _writer.Data[countPos + 1] = (byte)(count >> 8);
            session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.Unreliable);
        }

        Begin();
        foreach (var entity in entities)
        {
            _entityWriter.Reset();
            _entityWriter.Put(entity.Get<NetworkIdComponent>().NetId.Id);
            SerializeDirtyComponents(entity, _entityWriter);

            // A single entity that can't fit an unreliable packet on its own goes reliably (LiteNetLib fragments those).
            if (_entityWriter.Length + header > max)
            {
                var big = new NetDataWriter();
                big.Put((byte)PacketType.WorldStateSync);
                big.Put((ushort)1);
                big.Put(_entityWriter.Data, 0, _entityWriter.Length);
                session.Peer.Send(big, channelNumber: 0, DeliveryMethod.ReliableOrdered);
                continue;
            }

            if (_writer.Length + _entityWriter.Length > max)
            {
                Flush();
                Begin();
            }
            _writer.Put(_entityWriter.Data, 0, _entityWriter.Length);
            count++;
        }
        Flush();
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

        ushort activeComponentCount = 0;
        foreach (var compType in componentTypes)
        {
            if (EntityComponentHelper.HasComponentDynamic(entity, compType))
            {
                activeComponentCount++;
            }
        }

        writer.Put(activeComponentCount);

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

        ushort activeComponentCount = 0;
        foreach (var compType in componentTypes)
        {
            if (_dirty.IsDirty(entity, compType) && EntityComponentHelper.HasComponentDynamic(entity, compType))
            {
                activeComponentCount++;
            }
        }


        writer.Put(activeComponentCount);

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
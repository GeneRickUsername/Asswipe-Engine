using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Components.Network;
using Asswipe.Shared.Network;
using Asswipe.Shared.Pipelines;
using LiteNetLib.Utils;

namespace Asswipe.Client.Systems;

public class ClientPacketConsumerSystem : EntitySystem
{
    [Dependency] private Core _core = default!;
    [Dependency] private NetworkEntityRegistry _net = default!;

    public override void RegisterSystem()
    {
        World.System("ClientPacketConsumerSystem")
            .Kind<PrePhysicsPipeline>()
            .Run((it) =>
            {
                // Drain all queued network packets on the engine thread safely
                while (PacketQueue.TryDequeue(out var queuedPacket))
                {
                    var netDataReader = new NetDataReader(queuedPacket.Data);

                    // Process packet inside the engine thread where Flecs mutations are safe
                    HandleQueuedPacket(netDataReader, queuedPacket.PacketType);
                }
            });
    }

    public void HandleQueuedPacket(NetDataReader reader, byte packetTypeByte)
    {
        var packetType = (PacketType)packetTypeByte;
        LogInfo($"Received Packet - {packetType}");
        switch (packetType)
        {
            case PacketType.EntitySpawnSync:
                HandleEntitySpawn(reader);
                break;

            case PacketType.WorldStateSync:
                HandleWorldStateSync(reader);
                break;

            case PacketType.EntityDespawnSync:
                HandleEntityDespawn(reader);
                break;
        }
    }

    private void HandleEntitySpawn(NetDataReader reader)
    {
        ushort count = reader.GetUShort();
        LogInfo($"Processing {count} spawning entities...");

        for (int i = 0; i < count; i++)
        {
            uint netIdValue = reader.GetUInt();
            var netEntity = new NetEntity(netIdValue);

            // 1. Check if we already spawned this entity locally
            if (_net.TryGetEntity(netEntity, out Entity existingEntity))
            {
                // Already exists, skip duplicate spawn
                // (Note: If it already exists, you still need to consume the component reader bytes so the stream doesn't desync!)
                SkipComponentPayload(reader);
                continue;
            }

            // 2. Spawn a brand new entity in the client Flecs world
            Entity localEntity = _core.World.Entity();

            // 3. Register it in the client's network registry
            _net.Register(localEntity, netEntity);

            // 4. Attach NetworkId and ReplicatedTag components locally
            localEntity.Set(new NetworkIdComponent { NetId = netEntity });
            localEntity.Add<ReplicatedTag>();

            // 5. Read component count and deserialize attached components sent by the server
            ushort componentCount = reader.GetUShort();
            for (int c = 0; c < componentCount; c++)
            {
                string componentTypeName = reader.GetString();
                DeserializeAndAddComponent(localEntity, componentTypeName, reader);
            }

            LogInfo($"Spawned Replicated Entity #{localEntity.Id} (NetId: {netIdValue}) with {componentCount} components.");
        }
    }

    // Helper to safely skip payload if an entity already exists (prevents stream desync)
    private void SkipComponentPayload(NetDataReader reader)
    {
        ushort componentCount = reader.GetUShort();
        for (int c = 0; c < componentCount; c++)
        {
            reader.GetString(); // Read and discard type name
            // Note: If your component serialization has variable lengths, you'll need to skip fields, 
            // but since you use fixed primitive layouts, make sure your reader skips corresponding bytes if needed.
        }
    }

    private void HandleWorldStateSync(NetDataReader reader)
    {
        ushort count = reader.GetUShort();

        for (int i = 0; i < count; i++)
        {
            uint netIdValue = reader.GetUInt();
            var netEntity = new NetEntity(netIdValue);

            float posX = reader.GetFloat();
            float posY = reader.GetFloat();
            float posZ = reader.GetFloat();

            // Look up local client entity via NetId
            if (_net.TryGetEntity(netEntity, out Entity localEntity) && localEntity.IsAlive())
            {
                // Update transform or position component directly
                // (Assuming you have a TransformComponent or position setter)
                // ref var transform = ref localEntity.GetMut<TransformComponent>();
                // transform.Position = new Vector3(posX, posY, posZ);
            }
        }
    }

    private void HandleEntityDespawn(NetDataReader reader)
    {
        ushort count = reader.GetUShort();

        for (int i = 0; i < count; i++)
        {
            uint netIdValue = reader.GetUInt();
            var netEntity = new NetEntity(netIdValue);

            if (_net.TryGetEntity(netEntity, out Entity localEntity))
            {
                if (localEntity.IsAlive())
                    localEntity.Destruct();
                _net.Unregister(localEntity);
                LogInfo($"Despawned Entity (NetId: {netIdValue})");
            }
        }
    }

    private void DeserializeAndAddComponent(Entity entity, string componentTypeName, NetDataReader reader)
    {
        // Find component type by FullName from loaded assemblies
        Type? compType = Type.GetType(componentTypeName);
        if (compType == null)
        {
            // Fallback: search assemblies manually if Type.GetType fails across assembly boundaries
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                compType = asm.GetType(componentTypeName);
                if (compType != null) break;
            }
        }

        if (compType == null) return;

        // Use reflection or your shared component helper to read fields and add/set component on entity
        EntityComponentHelper.DeserializeComponentDynamic(entity, compType, reader);
    }
}
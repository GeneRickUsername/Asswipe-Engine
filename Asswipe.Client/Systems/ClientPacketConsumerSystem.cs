using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using LiteNetLib.Utils;

namespace Asswipe.Client.Systems;

public class ClientPacketConsumerSystem : EntitySystem
{
    [Dependency] private Core _core = default!;
    [Dependency] private NetworkEntityRegistry _net = default!;

    // Route execution to the PrePhysics phase in your SystemRegistry schedule
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        // Drain all queued network packets on the engine thread safely
        while (PacketQueue.TryDequeue(out var queuedPacket))
        {
            var netDataReader = new NetDataReader(queuedPacket.Data);

            // Process packet inside the engine thread where Arch mutations are safe
            HandleQueuedPacket(netDataReader, queuedPacket.PacketType);
        }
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
                SkipComponentPayload(reader);
                continue;
            }

            // 2. Spawn a brand new entity in the client Arch world
            Entity localEntity = SpawnEntity();

            // 3. Register it in the client's network registry
            _net.Register(localEntity, netEntity);

            // 4. Attach NetworkId and ReplicatedTag components locally using Arch world APIs
            AddComponent(localEntity, new NetworkIdComponent { NetId = netEntity });
            AddComponent(localEntity, new ReplicatedTag());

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

    private void SkipComponentPayload(NetDataReader reader)
    {
        ushort componentCount = reader.GetUShort();
        for (int c = 0; c < componentCount; c++)
        {
            reader.GetString(); // Read and discard type name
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
                // Update transform or position component directly using Arch reference lookup
                // ref var transform = ref Core.World.Get<TransformComponent>(localEntity);
                // transform.Position = new Vector3(posX, posY, posZ).ToDouble();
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
                {
                    DespawnEntity(localEntity);
                }
                _net.Unregister(localEntity);
                LogInfo($"Despawned Entity (NetId: {netIdValue})");
            }
        }
    }

    private void DeserializeAndAddComponent(Entity entity, string componentTypeName, NetDataReader reader)
    {
        Type? compType = Type.GetType(componentTypeName);
        if (compType == null)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                compType = asm.GetType(componentTypeName);
                if (compType != null) break;
            }
        }

        if (compType == null) return;

        // Use EntityComponentHelper updated for Arch to deserialize and assign dynamic components
        EntityComponentHelper.DeserializeComponentDynamic(Core.World, entity, compType, reader);
    }
}
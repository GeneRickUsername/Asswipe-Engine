using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Networking;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Player;
using LiteNetLib.Utils;
using System.Numerics;
using Silk.NET.Maths;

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
        if (packetType != PacketType.WorldStateSync && packetType != PacketType.Message)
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

            case PacketType.Message:
                Core.NetworkMessageManager.InvokeHandler(null, reader);
                break;
        }
    }

    private readonly QueryDescription _localMapQuery = new QueryDescription().WithAll<LocalMapEntityComponent>();
    private readonly List<Entity> _localMapEntities = new();

    /// <summary>
    /// A standalone client loads the map itself; a server replicates the same map entities under NetIds, which
    /// <see cref="HandleEntitySpawn"/> can't match to the local ones. Keeping both put two copies of every map entity on
    /// top of each other (two player meshes per spot, each running its own locomotion and IK toward the same targets).
    /// Drop the local copies (children cascade via ParentCleanupSystem) once the server starts sending entities.
    /// </summary>
    private void DropLocalMapCopy()
    {
        _localMapEntities.Clear();
        Core.World.Query(in _localMapQuery, (Entity entity) => _localMapEntities.Add(entity));
        if (_localMapEntities.Count == 0) return;

        foreach (var entity in _localMapEntities)
        {
            if (entity.IsAlive())
                DespawnEntity(entity);
        }

        LogInfo($"Server is replicating the world; despawned {_localMapEntities.Count} entities from the local standalone map.");
    }

    private void HandleEntitySpawn(NetDataReader reader)
    {
        ushort count = reader.GetUShort();
        if (count > 0)
            DropLocalMapCopy();
        LogInfo($"Processing {count} spawning entities...");

        for (int i = 0; i < count; i++)
        {
            uint netIdValue = reader.GetUInt();
            var netEntity = new NetEntity(netIdValue);

            // 1. Already known (e.g. it left and re-entered view): refresh its components instead of dropping the payload.
            if (_net.TryGetEntity(netEntity, out Entity existingEntity) && existingEntity.IsAlive())
            {
                ReadComponents(existingEntity, reader);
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
            ushort componentCount = ReadComponents(localEntity, reader);

            // The rig's pole/camera are per-machine entities: the server's ids mean nothing here, so the client builds its own.
            if (localEntity.Has<CharacterRigComponent>())
            {
                ref var rig = ref localEntity.Get<CharacterRigComponent>();
                rig.Pole = Entity.Null;
                rig.Camera = Entity.Null;
            }

            EntityReplicated?.Invoke(localEntity, netIdValue);
            LogInfo($"Spawned Replicated Entity #{localEntity.Id} (NetId: {netIdValue}) with {componentCount} components.");
        }
    }

    /// <summary>Fired after a new replicated entity has all its components (the local player binds here).</summary>
    public event Action<Entity, uint>? EntityReplicated;

    /// <summary>Simulation state the client predicts for its own character; the server's copy is not applied over it.</summary>
    private static readonly HashSet<Type> PredictedOwned = new()
    {
        typeof(Asswipe.Shared.Components.Movement.CombatMovementComponent),
        typeof(AimComponent),
        typeof(CharacterRigComponent),
        typeof(Asswipe.Shared.Components.IK.ProceduralLocomotionComponent),
    };

    /// <summary>
    /// The server's transform for the predicted character, raised after the whole entity is read (so its
    /// <see cref="InputAckComponent"/> is current). NetworkPlayerSystem reconciles against its input history.
    /// </summary>
    public event Action<Entity, TransformComponent>? PredictedTransformReceived;
    public int WorldStateUpdates { get; private set; }
    /// <summary>The server's firearm state for the predicted character (NetworkPlayerSystem decides when to adopt it).</summary>
    public event Action<Entity, Asswipe.Shared.Components.Weapons.FirearmComponent>? PredictedFirearmReceived;

    private ushort ReadComponents(Entity entity, NetDataReader reader)
    {
        ushort componentCount = reader.GetUShort();
        bool predicted = entity.Has<PredictedLocallyComponent>();
        TransformComponent? serverTransform = null;
        object? serverFirearm = null;
        for (int c = 0; c < componentCount; c++)
        {
            string componentTypeName = reader.GetString();
            Type? type = ResolveType(componentTypeName);
            if (type == null)
            {
                // Can't size the payload of an unknown type, so the rest of this packet is unreadable.
                LogWarning($"Unknown replicated component '{componentTypeName}'; dropping the rest of the packet.");
                reader.SetPosition(reader.RawDataSize);
                return componentCount;
            }

            if (predicted && PredictedOwned.Contains(type))
            {
                EntityComponentHelper.ReadComponentBoxed(type, reader); // consume, keep the local prediction
                continue;
            }

            if (predicted && type == typeof(Asswipe.Shared.Components.Weapons.FirearmComponent))
            {
                serverFirearm = EntityComponentHelper.ReadComponentBoxed(type, reader);
                continue;
            }

            if (predicted && type == typeof(TransformComponent))
            {
                serverTransform = (TransformComponent)EntityComponentHelper.ReadComponentBoxed(type, reader);
                continue;
            }

            if (type == typeof(CharacterRigComponent) && entity.Has<CharacterRigComponent>())
            {
                // Tuning may change, but keep this machine's own pole/camera entities.
                var keep = entity.Get<CharacterRigComponent>();
                EntityComponentHelper.DeserializeComponentDynamic(Core.World, entity, type, reader);
                ref var rig = ref entity.Get<CharacterRigComponent>();
                rig.Pole = keep.Pole;
                rig.Camera = keep.Camera;
                continue;
            }

            EntityComponentHelper.DeserializeComponentDynamic(Core.World, entity, type, reader);
        }
        if (serverTransform is { } st)
            PredictedTransformReceived?.Invoke(entity, st);
        if (serverFirearm is Asswipe.Shared.Components.Weapons.FirearmComponent sf)
            PredictedFirearmReceived?.Invoke(entity, sf);
        return componentCount;
    }

    private void HandleWorldStateSync(NetDataReader reader)
    {
        ushort count = reader.GetUShort();

        for (int i = 0; i < count; i++)
        {
            uint netIdValue = reader.GetUInt();
            var netEntity = new NetEntity(netIdValue);

            if (_net.TryGetEntity(netEntity, out Entity localEntity) && localEntity.IsAlive())
            {
                ReadComponents(localEntity, reader);
                WorldStateUpdates++;
            }
            else
            {
                // Unknown entity: still consume its payload so the following entities line up.
                ushort componentCount = reader.GetUShort();
                for (int c = 0; c < componentCount; c++)
                {
                    Type? type = ResolveType(reader.GetString());
                    if (type == null) return;
                    EntityComponentHelper.ReadComponentBoxed(type, reader);
                }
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

    private static readonly Dictionary<string, Type?> TypeCache = new();

    private static Type? ResolveType(string componentTypeName)
    {
        if (TypeCache.TryGetValue(componentTypeName, out var cached)) return cached;
        Type? compType = Type.GetType(componentTypeName);
        if (compType == null)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                compType = asm.GetType(componentTypeName);
                if (compType != null) break;
            }
        }
        TypeCache[componentTypeName] = compType;
        return compType;
    }
}

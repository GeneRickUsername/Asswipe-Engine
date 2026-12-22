using Arch.Core.Extensions;
using Asswipe.Client.Components.Networking;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using LiteNetLib.Utils;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Client.Systems;

public class ClientPacketConsumerSystem : EntitySystem
{
    [Dependency] private Core _core = default!;
    [Dependency] private NetworkEntityRegistry _net = default!;

    private NetworkEntityReferences _references = null!;
    /// <summary>Components that point at entities which haven't arrived: read again when one does.</summary>
    private readonly Dictionary<(Entity Entity, Type Type), (byte[] Data, uint[] Missing)> _waiting = new();

    // Route execution to the PrePhysics phase in your SystemRegistry schedule
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
        _references = new NetworkEntityReferences(_net);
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

            case PacketType.ComponentRemoveSync:
                HandleComponentRemoval(reader);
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

        // 1. Every id comes first: create and register the new entities before reading components that may refer to them.
        var entities = new (Entity Entity, uint NetId, bool Known)[count];
        for (int i = 0; i < count; i++)
        {
            uint netIdValue = reader.GetUInt();
            var netEntity = new NetEntity(netIdValue);
            if (_net.TryGetEntity(netEntity, out Entity existingEntity) && existingEntity.IsAlive())
            {
                entities[i] = (existingEntity, netIdValue, true);
                continue;
            }

            Entity localEntity = SpawnEntity();
            _net.Register(localEntity, netEntity);
            AddComponent(localEntity, new NetworkIdComponent { NetId = netEntity });
            AddComponent(localEntity, new ReplicatedTag());
            entities[i] = (localEntity, netIdValue, false);
        }

        foreach (var (localEntity, netIdValue, known) in entities)
        {
            // 2. Deserialize the components sent by the server. One already known (it left and re-entered view) is refreshed.
            ushort componentCount = ReadComponents(localEntity, reader);
            if (known) continue;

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
        ResolveWaiting();
    }

    /// <summary>Reads a component onto the entity, and keeps its data while it points at something that isn't here yet.</summary>
    private void Apply(Entity entity, Type type, NetDataReader reader)
    {
        int start = reader.Position;
        _references.Missing.Clear();
        EntityComponentHelper.DeserializeComponentDynamic(Core.World, entity, type, reader, _references);
        if (_references.Missing.Count == 0) _waiting.Remove((entity, type));
        else _waiting[(entity, type)] = (reader.RawData[start..reader.Position], _references.Missing.ToArray());
    }

    private void ResolveWaiting()
    {
        foreach (var (key, wait) in _waiting.ToArray())
        {
            if (!key.Entity.IsAlive()) _waiting.Remove(key);
            else if (wait.Missing.Any(id => _net.TryGetEntity(new NetEntity(id), out _)) && !SkipsServer(key.Entity, key.Type))
                Apply(key.Entity, key.Type, new NetDataReader(wait.Data));
        }
    }

    private static bool SkipsServer(Entity entity, Type type) => entity.Has<PredictedLocallyComponent>() &&
        (PredictedOwned.Contains(type) || type == typeof(FirearmComponent) || type == typeof(TransformComponent));

    private void HandleComponentRemoval(NetDataReader reader)
    {
        ushort count = reader.GetUShort();
        for (int i = 0; i < count; i++)
        {
            bool known = _net.TryGetEntity(new NetEntity(reader.GetUInt()), out var entity) && entity.IsAlive();
            ushort types = reader.GetUShort();
            for (int t = 0; t < types; t++)
            {
                if (ResolveType(reader.GetString()) is not { } type || !known) continue;
                _waiting.Remove((entity, type));
                if (EntityComponentHelper.HasComponentDynamic(entity, type)) RemoveDynamic(entity, type);
            }
        }
    }

    private void RemoveDynamic(Entity entity, Type type) =>
        typeof(EntitySystem).GetMethod(nameof(RemoveComponent))!.MakeGenericMethod(type).Invoke(this, [entity]);

    /// <summary>Fired after a new replicated entity has all its components (the local player binds here).</summary>
    public event Action<Entity, uint>? EntityReplicated;

    /// <summary>Before a replicated entity is removed because the server says so.</summary>
    public event Action<Entity>? EntityLeaving;

    /// <summary>Simulation state the client predicts for its own character; the server's copy is not applied over it.</summary>
    private static readonly HashSet<Type> PredictedOwned = new()
    {
        typeof(CombatMovementComponent),
        typeof(AimComponent),
        typeof(CharacterRigComponent),
        typeof(ProceduralLocomotionComponent),
    };

    /// <summary>
    /// The server's transform for the predicted character, raised after the whole entity is read (so its
    /// <see cref="InputAckComponent"/> is current). NetworkPlayerSystem reconciles against its input history.
    /// </summary>
    public event Action<Entity, TransformComponent>? PredictedTransformReceived;
    public int WorldStateUpdates { get; private set; }
    /// <summary>The server's firearm state for the predicted character (NetworkPlayerSystem decides when to adopt it).</summary>
    public event Action<Entity, FirearmComponent>? PredictedFirearmReceived;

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

            if (predicted && type == typeof(FirearmComponent))
            {
                serverFirearm = EntityComponentHelper.ReadComponentBoxed(type, reader);
                continue;
            }

            if (predicted && type == typeof(TransformComponent))
            {
                serverTransform = (TransformComponent)EntityComponentHelper.ReadComponentBoxed(type, reader);
                continue;
            }

            // In a hand here, an item's transform is relative to that hand.
            if (type == typeof(TransformComponent) && entity.Has<ItemPlacementComponent>() && entity.Has<ParentComponent>())
            {
                EntityComponentHelper.ReadComponentBoxed(type, reader);
                continue;
            }

            if (type == typeof(CharacterRigComponent) && entity.Has<CharacterRigComponent>())
            {
                // Tuning may change, but keep this machine's own pole/camera entities.
                var keep = entity.Get<CharacterRigComponent>();
                Apply(entity, type, reader);
                ref var rig = ref entity.Get<CharacterRigComponent>();
                rig.Pole = keep.Pole;
                rig.Camera = keep.Camera;
                continue;
            }

            Apply(entity, type, reader);
        }
        if (serverTransform is { } st)
            PredictedTransformReceived?.Invoke(entity, st);
        if (serverFirearm is FirearmComponent sf)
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
                    EntityLeaving?.Invoke(localEntity);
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

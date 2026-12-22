using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Server;

public class ServerEntityManager : EngineClass
{
    [Dependency] private PrototypeManager _proto = default!;
    [Dependency] private NetworkEntityRegistry _netEntityRegistry = default!;

    public uint NextNetEntityId = 1;

    /// <summary>
    /// Spawns a replicated entity from a prototype on the server, assigning it a NetEntity and registering it for PVS.
    /// </summary>
    public Entity SpawnReplicated(World world, ProtoId<EntityPrototype> protoId, Vector3 initialPosition, Dictionary<Type, Dictionary<string, object>>? overrides = null)
    {
        // 1. Spawn entity from prototype using your updated PrototypeManager (passing Arch world context if needed)
        Entity entity = _proto.SpawnFromPrototype(protoId, overrides);

        // Arch uses default(Entity) to represent an invalid or dead entity handle
        if (!entity.IsAlive())
        {
            LogError($"Failed to spawn entity from prototype '{protoId}'");
            return default;
        }

        // 2. Generate a unique server-side NetEntity ID
        NetEntity netEntity = new NetEntity(NextNetEntityId++);

        // 3. Attach or update NetworkIdComponent in Arch
        var netIdComp = new NetworkIdComponent { NetId = netEntity };
        if (world.Has<NetworkIdComponent>(entity))
            world.Set(entity, netIdComp);
        else
            world.Add(entity, netIdComp);

        // 4. Ensure it has the ReplicatedTag so ServerPvsSystem tracks it
        if (!world.Has<ReplicatedTag>(entity))
            world.Add(entity, new ReplicatedTag());

        // 5. Apply initial position to TransformComponent
        if (entity.Has<TransformComponent>())
        {
            ref var transform = ref world.Get<TransformComponent>(entity);
            transform.Position = new Vector3D<double>(initialPosition.X, initialPosition.Y, initialPosition.Z);
            world.Set(entity, transform);
            var ev = new ComponentSetEvent(entity, typeof(TransformComponent));
            EventBus.Send(ref ev);
        }
        else
        {
            entity.Add(new TransformComponent
            {
                Position = new Vector3D<double>(initialPosition.X, initialPosition.Y, initialPosition.Z),
                Rotation = Quaternion.Identity,
                Scale = new Vector3(1, 1, 1),
                WorldMatrix = Matrix4X4<double>.Identity
            });
        }

        // 6. Register in the global NetworkEntityRegistry for reverse lookups
        _netEntityRegistry.Register(entity, netEntity);
        SeedRandom(entity);

        LogInfo($"Spawned replicated entity '{protoId}' with NetId {netEntity.Id}");
        return entity;
    }

    /// <summary>
    /// Gives an already spawned entity (map objects, characters spawned by MapSystem) a NetEntity, the ReplicatedTag and a
    /// registry entry, so ServerPvsSystem streams it to clients. Idempotent.
    /// </summary>
    public NetEntity RegisterReplicated(Entity entity)
    {
        if (!entity.IsAlive()) return NetEntity.Invalid;
        if (_netEntityRegistry.TryGetNetId(entity, out NetEntity existing)) return existing;

        NetEntity netEntity = new NetEntity(NextNetEntityId++);
        var netIdComp = new NetworkIdComponent { NetId = netEntity };
        if (entity.Has<NetworkIdComponent>()) entity.Set(netIdComp);
        else entity.Add(netIdComp);
        if (!entity.Has<ReplicatedTag>()) entity.Add(new ReplicatedTag());
        _netEntityRegistry.Register(entity, netEntity);
        SeedRandom(entity);
        return netEntity;
    }

    /// <summary>The fighter's random streams start from the server's seeds, so every client draws the same numbers.</summary>
    private static void SeedRandom(Entity entity)
    {
        if (entity.Has<CombatActionComponent>()) Seed(ref entity.Get<CombatActionComponent>().Random);
        if (entity.Has<NerveComponent>()) Seed(ref entity.Get<NerveComponent>().Random);

        static void Seed(ref SharedRandom random)
        {
            if (random.Seed == 0) random.Seed = (uint)Random.Shared.NextInt64(1, 1L + uint.MaxValue);
        }
    }

    /// <summary>
    /// Despawns a replicated entity (through <paramref name="despawner"/>, so EntityBeforeDeletedEvent fires and owned
    /// parts such as a character's rig go with it) and cleans up network registries. PVS sends the despawn.
    /// </summary>
    public void DespawnReplicated(EntitySystem despawner, Entity entity)
    {
        if (entity == default || !entity.IsAlive()) return;

        if (_netEntityRegistry.TryGetNetId(entity, out _))
            _netEntityRegistry.Unregister(entity);

        despawner.DespawnEntity(entity);
    }
}
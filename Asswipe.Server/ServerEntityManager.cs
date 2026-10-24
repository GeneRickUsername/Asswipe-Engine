using System.Numerics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine.Components.Network;
using Asswipe.Shared.Engine.Network;
using Asswipe.Shared.Network;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Server.Services;

public class ServerEntityManager : EngineClass
{
    [Dependency] private PrototypeManager _prototypes = default!;
    [Dependency] private NetworkEntityRegistry _netEntityRegistry = default!;

    private uint _nextNetEntityId = 1;

    /// <summary>
    /// Spawns a replicated entity from a prototype on the server, assigning it a NetEntity and registering it for PVS.
    /// </summary>
    public Entity SpawnReplicated(ProtoId<EntityPrototype> protoId, Vector3 initialPosition, Dictionary<Type, Dictionary<string, object>>? overrides = null)
    {
        // 1. Spawn entity from prototype using your existing PrototypeManager
        Entity entity = _prototypes.SpawnFromPrototype(protoId, overrides);
        if (!entity.IsAlive())
        {
            LogError($"[ServerEntityManager] Failed to spawn entity from prototype '{protoId}'");
            return default;
        }

        // 2. Generate a unique server-side NetEntity ID
        NetEntity netEntity = new NetEntity(_nextNetEntityId++);

        // 3. Attach or update NetworkIdComponent
        entity.Set(new NetworkIdComponent { NetId = netEntity });

        // 4. Ensure it has the ReplicatedTag so ServerPvsSystem tracks it
        if (!entity.Has<ReplicatedTag>())
        {
            entity.Add<ReplicatedTag>();
        }

        // 5. Apply initial position to TransformComponent
        if (entity.Has<TransformComponent>())
        {
            ref var transform = ref entity.GetMut<TransformComponent>();
            // Assuming your engine uses a custom vector type or Vector3D, adapt as needed:
            transform.Position = new Vector3D<double>(initialPosition.X, initialPosition.Y, initialPosition.Z);
        }

        // 6. Register in the global NetworkEntityRegistry for reverse lookups
        _netEntityRegistry.Register(entity, netEntity);

        LogInfo($"[ServerEntityManager] Spawned replicated entity '{protoId}' with NetId {netEntity.Id}");
        return entity;
    }

    /// <summary>
    /// Despawns a replicated entity and cleans up network registries.
    /// </summary>
    public void DespawnReplicated(Entity entity)
    {
        if (!entity.IsAlive()) return;

        if (_netEntityRegistry.TryGetNetId(entity, out NetEntity netEntity))
        {
            _netEntityRegistry.Unregister(entity);
        }

        entity.Destruct(); // Or world deletion call depending on Flecs API wrapper
    }
}
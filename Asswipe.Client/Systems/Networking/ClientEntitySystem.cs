using Asswipe.Shared.Components;
using Asswipe.Shared.Engine.Components.Network;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;

namespace Asswipe.Systems.Networking;

public class ClientEntitySystem : EntitySystem
{
    private readonly Dictionary<NetEntity, Entity> _netToLocalEntity = new();

    public Entity GetOrCreateEntity(NetEntity netEntity)
    {
        if (_netToLocalEntity.TryGetValue(netEntity, out var localEntity) && localEntity.IsAlive())
        {
            return localEntity;
        }

        // Spawn a new local representation for this network entity
        Entity newEntity = World.Entity()
            .Set(new NetworkIdComponent { NetId = netEntity })
            .Set(new TransformComponent()); // Default transform

        _netToLocalEntity[netEntity] = newEntity;
        return newEntity;
    }

    public void DespawnStaleEntities(HashSet<NetEntity> currentServerVisibleSet)
    {
        // Find entities that are no longer in the server's PVS for this client
        List<NetEntity> toRemove = new();
        foreach (var kvp in _netToLocalEntity)
        {
            if (!currentServerVisibleSet.Contains(kvp.Key))
            {
                kvp.Value.Destruct();
                toRemove.Add(kvp.Key);
            }
        }

        foreach (var netId in toRemove)
        {
            _netToLocalEntity.Remove(netId);
        }
    }
}

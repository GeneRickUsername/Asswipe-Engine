using Arch.Core.Extensions;
using Asswipe.Shared.Components.Networking;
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

        // Spawn a new local representation for this network entity in Arch
        Entity newEntity = SpawnEntity();
        AddComponent(newEntity, new NetworkIdComponent { NetId = netEntity });
        // AddComponent(newEntity, new TransformComponent()); // Default transform if needed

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
                if (kvp.Value.IsAlive())
                    DespawnEntity(kvp.Value);
                toRemove.Add(kvp.Key);
            }
        }

        foreach (var netId in toRemove)
        {
            _netToLocalEntity.Remove(netId);
        }
    }

    public override void Update(float deltaTime) { }
}
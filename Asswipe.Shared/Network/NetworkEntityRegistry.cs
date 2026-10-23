using Asswipe.Shared.Network;

namespace Asswipe.Shared.Engine.Network;

public class NetworkEntityRegistry
{
    // Maps network IDs to local engine entities
    private readonly Dictionary<NetEntity, Entity> _netToEntity = new();

    // Maps local entities back to network IDs
    private readonly Dictionary<Entity, NetEntity> _entityToNet = new();

    public void Register(Entity entity, NetEntity netId)
    {
        _netToEntity[netId] = entity;
        _entityToNet[entity] = netId;
    }

    public void Unregister(Entity entity)
    {
        if (_entityToNet.TryGetValue(entity, out NetEntity netId))
        {
            _entityToNet.Remove(entity);
            _netToEntity.Remove(netId);
        }
    }

    public bool TryGetEntity(NetEntity netId, out Entity entity)
    {
        return _netToEntity.TryGetValue(netId, out entity);
    }

    public bool TryGetNetId(Entity entity, out NetEntity netId)
    {
        return _entityToNet.TryGetValue(entity, out netId);
    }

    public void Clear()
    {
        _netToEntity.Clear();
        _entityToNet.Clear();
    }
}
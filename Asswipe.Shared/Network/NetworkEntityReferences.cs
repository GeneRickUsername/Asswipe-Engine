namespace Asswipe.Shared.Network;

/// <summary>
/// Entity fields on the wire: an entity's local id means nothing on another machine, so its network id is sent instead
/// (0 for none, or for one that isn't replicated). Ids read before their entity has arrived are kept in <see cref="Missing"/>.
/// </summary>
public sealed class NetworkEntityReferences(NetworkEntityRegistry registry)
{
    public readonly HashSet<uint> Missing = new();

    public uint IdOf(Entity entity) => registry.TryGetNetId(entity, out var id) ? id.Id : 0u;

    public Entity Resolve(uint id)
    {
        if (id == 0) return Entity.Null;
        if (registry.TryGetEntity(new NetEntity(id), out var entity)) return entity;
        Missing.Add(id);
        return Entity.Null;
    }
}

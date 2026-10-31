using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Network;
using Asswipe.Shared.YAML;

namespace Asswipe.Server.Services;

public sealed class ServerMapLoader : MapLoader
{
    [Dependency] private readonly NetworkEntityRegistry _net = default!;
    [Dependency] private readonly ServerEntityManager _ent = default!;

    public ServerMapLoader(World world, PrototypeManager prototypeManager) : base(world, prototypeManager) { }

    protected override void OnEntityLoaded(int mapUid, Entity entity, List<Dictionary<string, object>> rawComponents)
    {
        base.OnEntityLoaded(mapUid, entity, rawComponents);

        // 1. Generate a unique server-side NetEntity ID for this map entity
        NetEntity netEntity = new NetEntity(_ent.NextNetEntityId++);

        // 2. Attach or update NetworkIdComponent
        entity.Set(new NetworkIdComponent { NetId = netEntity });

        // 3. Ensure it has the ReplicatedTag so ServerPvsSystem broadcasts it to clients
        if (!entity.Has<ReplicatedTag>())
        {
            entity.Add<ReplicatedTag>();
        }

        // 4. Register in the global network registry for reverse lookups
        _net.Register(entity, netEntity);

        LogInfo($"Registered map entity (MapUid: {mapUid}) with NetId {netEntity.Id}");
    }
}
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Network;
using Asswipe.Shared.YAML;

namespace Asswipe.Server.Services;

public sealed class ServerMapLoader : MapLoader
{
    [Dependency] private readonly NetworkEntityRegistry _net = default!;
    [Dependency] private readonly ServerEntityManager _ent = default!;

    public ServerMapLoader(World world, PrototypeManager prototypeManager) : base(world, prototypeManager) { }

    protected override void OnEntityLoaded(int mapUid, Entity entity, List<Dictionary<string, object>> rawComponents, string protoName)
    {
        base.OnEntityLoaded(mapUid, entity, rawComponents, protoName);

        // 1. Generate a unique server-side NetEntity ID for this map entity
        NetEntity netEntity = new NetEntity(_ent.NextNetEntityId++);

        // 2. Attach or update NetworkIdComponent safely in Arch
        var netIdComp = new NetworkIdComponent { NetId = netEntity };
        if (entity.Has<NetworkIdComponent>())
            entity.Set(netIdComp);
        else
            entity.Add(netIdComp);

        // 3. Ensure it has the ReplicatedTag so ServerPvsSystem broadcasts it to clients
        if (!entity.Has<ReplicatedTag>())
            entity.Add(new ReplicatedTag()); // Also wrap struct instantiation properly if needed

        // 4. Register in the global network registry for reverse lookups
        _net.Register(entity, netEntity);

        LogInfo($"Registered map entity (MapUid: {mapUid}, Proto: {protoName}) with NetId {netEntity.Id}");
    }
}
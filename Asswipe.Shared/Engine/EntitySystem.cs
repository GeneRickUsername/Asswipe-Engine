using Asswipe.Shared.Engine.Network;
using Asswipe.Shared.Network;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Engine;

public abstract class EntitySystem : EngineClass, IEntitySystem
{
    [Dependency] public PrototypeManager Proto = default!;
    [Dependency] private NetworkDirtyManager _dirt = default!;

    public Core Core;
    public World World;

    public NetEntity GetNetEntity(Entity ent) => !Core.NetworkEntityRegistry.TryGetNetId(ent, out var netEnt) ? NetEntity.Invalid : netEnt;
    public Entity GetEntity(NetEntity netEnt) => !Core.NetworkEntityRegistry.TryGetEntity(netEnt, out var ent) ? Entity.Null() : ent;
    public void Dirty<T>(Entity ent) where T : struct => _dirt.MarkDirty<T>(ent);
    public virtual void RegisterSystem() { }
}

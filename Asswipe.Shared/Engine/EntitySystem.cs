using Asswipe.Shared.Events;
using Asswipe.Shared.Events.Terrain;
using Asswipe.Shared.Network;
using Asswipe.Shared.YAML;
using LiteNetLib;

namespace Asswipe.Shared.Engine;

public abstract class EntitySystem : EngineClass, IEntitySystem
{
    [Dependency] public PrototypeManager Proto = default!;
    [Dependency] private NetworkDirtyManager _dirt = default!;
    [Dependency] private NetworkMessageManager Message = default!;
    [Dependency] public Core Core = default!;

    public World World;

    public NetEntity GetNetEntity(Entity ent) => !Core.NetworkEntityRegistry.TryGetNetId(ent, out var netEnt) ? NetEntity.Invalid : netEnt;
    public Entity GetEntity(NetEntity netEnt) => !Core.NetworkEntityRegistry.TryGetEntity(netEnt, out var ent) ? Entity.Null() : ent;
    public void Dirty<T>(Entity ent) where T : struct => _dirt.MarkDirty<T>(ent);
    public virtual void RegisterSystem() { }

    public void Register()
    {
        Message.AutoRegisterEvents(this);
        RegisterSystem();
    }

    /// <summary>
    /// Clean, decoupled network event dispatcher. 
    /// Delegates routing entirely to the module-specific NetworkMessageManager.
    /// </summary>
    public void RaiseNetworkEvent(NetManager netManager, NetEntity netEnt, INetworkMessage message, NetPeer? netPeer = null)
    {
        NetPeer? resolvedPeer = netPeer;
        if (resolvedPeer is not { } && !Core.IsServer)
            resolvedPeer = netManager.FirstPeer;
        Message.SendMessage(netManager, netPeer, message);
    }

    /// <summary>
    /// Raises a local ECS event on a specific entity with no data payload.
    /// </summary>
    public void RaiseLocalEvent<T>(Entity entity) where T : struct
    {
        Core.World.Event<T>().Id(Ecs.Wildcard).Entity(entity).Emit();
    }


    /// <summary>
    /// Raises a local ECS event on a specific entity with a struct payload passed by reference.
    /// </summary>
    public unsafe void RaiseLocalEvent<TEvent, TData>(Entity entity, ref TData localEvent)
        where TEvent : struct
        where TData : unmanaged
    {
        fixed (TData* ptr = &localEvent)
        {
            Core.World.Event<TEvent>()
                .Id<TData>()
                .Entity(entity)
                .Ctx(ptr)
                .Emit();
        }
    }
}
using Asswipe.Shared.Network;
using Asswipe.Shared.YAML;
using LiteNetLib;

namespace Asswipe.Shared.Engine;

public abstract partial class EntitySystem : EngineClass, IEntitySystem
{
    [Dependency] public PrototypeManager Proto = default!;
    [Dependency] private NetworkDirtyManager _dirt = default!;
    [Dependency] private NetworkMessageManager Message = default!;
    [Dependency] public Core Core = default!;
    [Dependency] public IGameTiming Timing = default!;

    public NetEntity GetNetEntity(Entity ent) => !Core.NetworkEntityRegistry.TryGetNetId(ent, out var netEnt) ? NetEntity.Invalid : netEnt;
    public Entity GetEntity(NetEntity netEnt) => !Core.NetworkEntityRegistry.TryGetEntity(netEnt, out var ent) ? default : ent;

    public void Dirty<T>(Entity ent) where T : struct => _dirt.MarkDirty<T>(ent);
    /// <summary>For a change that happens once: sent reliably.</summary>
    public void DirtyReliable<T>(Entity ent) where T : struct => _dirt.MarkDirtyReliable<T>(ent);
    public virtual void RegisterSystem() { }

    public virtual ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>Ordering inside <see cref="Phase"/>. Lower runs first.</summary>
    public virtual int Order => 0;

    public void Register()
    {
        Message.AutoRegisterEvents(this);
        RegisterSystem();
    }

    public void RaiseNetworkEvent(NetManager netManager, NetEntity netEnt, INetworkMessage message, NetPeer? netPeer = null)
    {
        NetPeer? resolvedPeer = netPeer;
        if (resolvedPeer is not { } && !Core.IsServer)
            resolvedPeer = netManager.FirstPeer;
        Message.SendMessage(netManager, netPeer, message);
    }

    public virtual void Update(float deltaTime) { }

    /// <summary>Raises <paramref name="ev"/> on <paramref name="target"/> (see <see cref="EventBus.Raise{T}"/>).</summary>
    public void RaiseLocalEvent<T>(Entity target, ref T ev, bool broadcast = false) where T : struct => EventBus.Raise(target, ref ev, broadcast);

    /// <summary>Broadcasts <paramref name="ev"/> to every <c>(ref T)</c> handler.</summary>
    public void RaiseLocalEvent<T>(ref T ev) where T : struct => EventBus.Send(ref ev);

    public Entity SpawnEntity()
    {
        Entity entity = Core.World.Create();
        var ev = new EntitySpawnedEvent(entity);
        EventBus.Send(ref ev);
        return entity;
    }

    public void DespawnEntity(Entity entity)
    {
        if (!Core.World.IsAlive(entity))
            return;

        var ev = new EntityBeforeDeletedEvent(entity);
        EventBus.Send(ref ev);

        CleanupEntityReferences(entity);
        Core.World.Destroy(entity);
    }

    public void AddComponent<T>(Entity entity, T component) where T : struct
    {
        if (!Core.World.IsAlive(entity)) return;

        if (Core.World.Has<T>(entity))
            Core.World.Set(entity, component);
        else
        {
            Core.World.Add(entity, component);
            _dirt.MarkDirtyReliable<T>(entity);
        }

        var ev = new ComponentAddedEvent(entity, typeof(T));
        EventBus.Send(ref ev);
        var evSet = new ComponentSetEvent(entity, typeof(T));
        EventBus.Send(ref evSet);
    }

    public void SetComponent<T>(Entity entity, T component) where T : struct
    {
        if (!Core.World.Has<T>(entity))
            return;

        Core.World.Set(entity, component);
        var ev = new ComponentSetEvent(entity, typeof(T));
        EventBus.Send(ref ev);
    }

    public void RemoveComponent<T>(Entity entity) where T : struct
    {
        if (!Core.World.IsAlive(entity)) return;

        if (Core.World.Has<T>(entity))
        {
            var ev = new ComponentRemovedEvent(entity, typeof(T));
            EventBus.Send(ref ev);
            Core.World.Remove<T>(entity);
            _dirt.MarkRemoved<T>(entity);
            // Optional: Fire removal event if needed
            //EventBus.Send(new ComponentRemovedEvent<T>(entity));
        }
    }

    [Event]
    public void OnEntitySpawned(ref EntitySpawnedEvent ev)
    {

    }

    [Event]
    public void OnEntityDeleted(ref EntityBeforeDeletedEvent ev)
    {

    }

    [Event]
    public void OnEntitySpawned(ref ComponentAddedEvent ev)
    {

    }

    [Event]
    public void OnEntitySpawned(ref ComponentSetEvent ev)
    {

    }

    [Event]
    public void OnEntityDeleted(ref ComponentRemovedEvent ev)
    {

    }

    // =========================================================================
    // 2. INTERCEPTED DESTRUCTION WITH PRE/POST EVENTS
    // =========================================================================

    private static void CleanupEntityReferences(Entity entity)
    {
        // Add your custom unmanaged resource teardown checks here
        // (e.g., Vulkan mesh unloading, Bepu static/body cleanup)
    }
}

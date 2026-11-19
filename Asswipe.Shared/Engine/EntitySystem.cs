using System.Reflection;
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

    public NetEntity GetNetEntity(Entity ent) => !Core.NetworkEntityRegistry.TryGetNetId(ent, out var netEnt) ? NetEntity.Invalid : netEnt;
    public Entity GetEntity(NetEntity netEnt) => !Core.NetworkEntityRegistry.TryGetEntity(netEnt, out var ent) ? default : ent;

    public void Dirty<T>(Entity ent) where T : struct => _dirt.MarkDirty<T>(ent);
    public virtual void RegisterSystem() { }

    public virtual ExecutionPhase Phase => ExecutionPhase.Main;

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

    public abstract void Update(float deltaTime);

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
            Core.World.Add(entity, component);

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
        
        var ev = new ComponentRemovedEvent(entity, typeof(T));
        EventBus.Send(ref ev);

        if (Core.World.Has<T>(entity))
        {
            // Optional: Fire pre-removal event if needed
            //EventBus.Send(new ComponentRemovedEvent<T>(entity));
            Core.World.Remove<T>(entity);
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

// Custom Event definitions for Arch.Bus
public readonly record struct EntityBeforeDeletedEvent(Entity Entity);
public readonly record struct EntitySpawnedEvent(Entity Entity);
public readonly record struct ComponentAddedEvent(Entity Entity, Type ComponentType);
public readonly record struct ComponentSetEvent(Entity Entity, Type ComponentType);
public readonly record struct ComponentRemovedEvent(Entity Entity, Type ComponentType);

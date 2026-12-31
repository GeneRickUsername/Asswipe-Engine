using Arch.Core.Extensions;

namespace Asswipe.Shared.Network;

public class NetworkDirtyManager : EngineClass
{
    // Tracks Entity -> Set of dirty Component Types
    private readonly Dictionary<int, HashSet<Type>> _dirtyEntities = new();
    private readonly Dictionary<int, HashSet<Type>> _reliable = new();
    private readonly Dictionary<int, HashSet<Type>> _removed = new();

    public bool IsServer { get; set; } = false; // Set to true on server initialization

    public void MarkDirty<T>(Entity entity) where T : struct
    {
        // If we are on the client, local mutations don't get replicated upstream this way. 
        // We can safely treat it as a no-op.
        if (!IsServer || !entity.IsAlive()) return;

        // Use a unique identifier or entity ID
        var entityId = entity.Id; // Or however your engine tracks unique entity keys

        if (!_dirtyEntities.TryGetValue(entityId, out var dirtyComps))
        {
            dirtyComps = new HashSet<Type>();
            _dirtyEntities[entityId] = dirtyComps;
        }

        dirtyComps.Add(typeof(T));
    }

    /// <summary>For a change that happens once: it is sent reliably, where <see cref="MarkDirty{T}"/> may be lost.</summary>
    public void MarkDirtyReliable<T>(Entity entity) where T : struct
    {
        if (!IsServer || !entity.IsAlive()) return;
        if (_removed.TryGetValue(entity.Id, out var removed)) removed.Remove(typeof(T));
        Mark(_reliable, entity, typeof(T));
    }

    /// <summary>The component was taken off, so clients take it off too.</summary>
    public void MarkRemoved<T>(Entity entity) where T : struct
    {
        if (!IsServer || !entity.IsAlive()) return;
        if (_reliable.TryGetValue(entity.Id, out var changed)) changed.Remove(typeof(T));
        Mark(_removed, entity, typeof(T));
    }

    private static void Mark(Dictionary<int, HashSet<Type>> marks, Entity entity, Type type)
    {
        if (!marks.TryGetValue(entity.Id, out var types)) marks[entity.Id] = types = new HashSet<Type>();
        types.Add(type);
    }

    /// <summary>Components of this entity to send reliably this tick.</summary>
    public IReadOnlyCollection<Type> ReliableOf(Entity entity) => _reliable.TryGetValue(entity.Id, out var types) ? types : Type.EmptyTypes;
    /// <summary>Components taken off this entity this tick.</summary>
    public IReadOnlyCollection<Type> RemovedOf(Entity entity) => _removed.TryGetValue(entity.Id, out var types) ? types : Type.EmptyTypes;

    public bool IsDirty(Entity entity, Type componentType)
    {
        if (!IsServer) return false;
        return _dirtyEntities.TryGetValue(entity.Id, out var comps) && comps.Contains(componentType);
    }

    public void ClearAll()
    {
        _dirtyEntities.Clear();
        _reliable.Clear();
        _removed.Clear();
    }
}
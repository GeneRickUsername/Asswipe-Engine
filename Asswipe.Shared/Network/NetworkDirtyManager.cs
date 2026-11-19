using Arch.Core.Extensions;

namespace Asswipe.Shared.Network;

public class NetworkDirtyManager : EngineClass
{
    // Tracks Entity -> Set of dirty Component Types
    private readonly Dictionary<int, HashSet<Type>> _dirtyEntities = new();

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

    public bool IsDirty(Entity entity, Type componentType)
    {
        if (!IsServer) return false;
        return _dirtyEntities.TryGetValue(entity.Id, out var comps) && comps.Contains(componentType);
    }

    public void ClearAll()
    {
        _dirtyEntities.Clear();
    }
}
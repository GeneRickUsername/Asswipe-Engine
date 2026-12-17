namespace Asswipe.Shared.Engine;

/// <summary>
/// A dictionary of per-rig state (anything keyed by a rig, a bone, or a (rig, name) pair) that cleans up after itself:
/// every entry whose entity is deleted is dropped (<see cref="RigMaps.Forget"/>, on
/// <see cref="EntityBeforeDeletedEvent"/>), and a periodic sweep (<see cref="RigMaps.SweepDead"/>) drops entries for
/// entities that died any other way. Systems keep it as a plain field and use it like any dictionary, with no size caps
/// that wipe the state of live rigs.
/// </summary>
public class RigMap<TKey, TValue> : Dictionary<TKey, TValue>, RigMaps.IRigMap where TKey : notnull
{
    private readonly Func<TKey, Entity> _entityOf;
    private readonly List<TKey> _drop = new();

    /// <param name="entityOf">The entity whose deletion ends an entry (the rig of a (rig, bone) key).</param>
    public RigMap(Func<TKey, Entity> entityOf)
    {
        _entityOf = entityOf;
        RigMaps.Register(this);
    }

    void RigMaps.IRigMap.Forget(Entity entity) => DropWhere(k => _entityOf(k) == entity);

    void RigMaps.IRigMap.SweepDead() => DropWhere(k => !SkeletonHierarchy.IsAlive(_entityOf(k)));

    private void DropWhere(Func<TKey, bool> drop)
    {
        if (Count == 0) return;
        _drop.Clear();
        foreach (var key in Keys)
            if (drop(key)) _drop.Add(key);
        foreach (var key in _drop) Remove(key);
    }
}

/// <summary>Per-entity state keyed by the entity itself (see <see cref="RigMap{TKey, TValue}"/>).</summary>
public sealed class RigMap<TValue> : RigMap<Entity, TValue>
{
    public RigMap() : base(static e => e) { }
}

/// <summary>Every live <see cref="RigMap{TKey, TValue}"/>, for the cleanup system.</summary>
public static class RigMaps
{
    public interface IRigMap
    {
        void Forget(Entity entity);
        void SweepDead();
    }

    private static readonly List<WeakReference<IRigMap>> Maps = new();

    internal static void Register(IRigMap map)
    {
        lock (Maps) Maps.Add(new WeakReference<IRigMap>(map));
    }

    /// <summary>Drops every entry of <paramref name="entity"/> from every map.</summary>
    public static void Forget(Entity entity) => ForEach(m => m.Forget(entity));

    /// <summary>Drops every entry whose entity is no longer alive.</summary>
    public static void SweepDead() => ForEach(m => m.SweepDead());

    private static void ForEach(Action<IRigMap> action)
    {
        lock (Maps)
        {
            for (int i = Maps.Count - 1; i >= 0; i--)
            {
                if (Maps[i].TryGetTarget(out var map)) action(map);
                else Maps.RemoveAt(i);
            }
        }
    }
}

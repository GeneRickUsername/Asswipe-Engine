namespace Asswipe.Shared.Engine;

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


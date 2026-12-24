using Arch.Core.Extensions;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Maps;

/// <summary>
/// Keeps the world like a map that is being edited. Only what changed is spawned again; the rest, and whoever looks at it, stays.
/// Nothing in it comes to life.
/// </summary>
public sealed class MapPatchSystem : EntitySystem
{
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private LevelStampSystem _stamps = default!;

    /// <summary>What every entity was spawned from, by uid.</summary>
    private readonly Dictionary<int, (string Written, Entity Entity)> _there = new();

    /// <summary>How often the whole map had to be loaded (tests).</summary>
    public int Loads { get; private set; }

    /// <summary>The entity of a uid of the map, or <see cref="Entity.Null"/>.</summary>
    public Entity EntityOf(int uid) => _there.TryGetValue(uid, out var known) && known.Entity.IsAlive() ? known.Entity : Entity.Null;

    /// <summary>Makes the world like the map. True when all of it was loaded again.</summary>
    /// <param name="waits">Changes to these are left for later, while they are being dragged.</param>
    public bool Show(MapDocument doc, string mapId, Func<MapEntity, bool>? waits = null)
    {
        var changed = new List<MapEntity>();
        bool whole = !ReferenceEquals(doc, _maps.Current);
        if (!whole)
        {
            foreach (var entry in doc.Entities)
            {
                if (_there.TryGetValue(entry.Uid, out var known) && known.Written == MapSerializer.Write(entry) || waits != null && waits(entry)) continue;
                changed.Add(entry);
                whole |= Carries(entry);
            }
            var left = doc.Entities.Select(e => e.Uid).ToHashSet();
            foreach (int uid in _there.Keys.Where(uid => !left.Contains(uid)).ToList())
            {
                var entity = _there[uid].Entity;
                whole |= entity.IsAlive() && (entity.Has<MapInfoComponent>() || entity.Has<PlanetComponent>() || entity.Has<SolarBodyComponent>());
                if (whole) break;
                Take(entity);
                _there.Remove(uid);
            }
        }
        if (whole)
        {
            Loads++;
            _there.Clear();
            var spawned = _maps.Load(doc, mapId, mapInit: false);
            foreach (var entity in spawned)
                if (doc.Find(entity.Get<MapEntityComponent>().Uid) is { } entry) Begin(entry, entity);
            return true;
        }
        foreach (var entry in changed)
        {
            bool near = _there.Remove(entry.Uid, out var known) && known.Entity.IsAlive() && known.Entity.Has<LevelStampStateComponent>() && known.Entity.Get<LevelStampStateComponent>().Loaded;
            Take(known.Entity);
            var entity = _maps.SpawnEntry(entry);
            if (entity != Entity.Null)
            {
                Begin(entry, entity);
                // A level that was there doesn't blink.
                if (near && entity.Has<LevelStampStateComponent>()) _stamps.Load(entity, out _);
            }
            else _there[entry.Uid] = (MapSerializer.Write(entry), Entity.Null); // don't try it every frame
        }
        return false;
    }

    /// <summary>Says that an entity already is what the map says, however it came to be so.</summary>
    public void Accept(MapEntity entry, Entity entity) => _there[entry.Uid] = (MapSerializer.Write(entry), entity);

    /// <summary>The entity of a uid is no longer the map's, and stays in the world.</summary>
    public void Forget(int uid) => _there.Remove(uid);

    /// <summary>What everything else on the map counts from can't be changed underneath it.</summary>
    private bool Carries(MapEntity entry) => Proto.Has<MapInfoComponent>(entry) || Proto.Has<PlanetComponent>(entry) || Proto.Has<SolarBodyComponent>(entry);

    private void Begin(MapEntity entry, Entity entity)
    {
        Accept(entry, entity);
        if (entity.Has<LevelStampComponent>()) _stamps.Begin(entity, mapInit: false);
    }

    private void Take(Entity entity)
    {
        if (entity == default || !entity.IsAlive()) return;
        if (entity.Has<LevelStampStateComponent>()) _stamps.Remove(entity, out _, force: true);
        else DespawnEntity(entity);
    }
}

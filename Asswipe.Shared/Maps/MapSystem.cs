using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Shared.Maps;

/// <summary>Raised after <see cref="MapSystem"/> despawned the current map (before a new one loads, or on leaving it).</summary>
public readonly record struct MapUnloadedEvent(string MapId);

/// <summary>Raised after <see cref="MapSystem"/> instantiated a map (client and server).</summary>
public readonly record struct MapLoadedEvent(string MapId, MapDocument Document);

/// <summary>
/// Raised by <see cref="MapSystem.SpawnCharacter(string, Vector3, float, bool, string?)"/> once a character is placed:
/// the single-player player, map enemy / item spawns and the server's players all come through it. The client's
/// InventorySystem dresses a character with a <c>LoadKit</c> component from it.
/// </summary>
public readonly record struct CharacterSpawnedEvent(Entity Entity, string Prototype, bool PlayerControlled);

/// <summary>
/// Loads <see cref="MapDocument"/>s into the world and unloads them again (client single player, the Map Editor, the
/// dedicated server). Every spawned entity carries a <see cref="MapEntityComponent"/>, so the map can be dropped as a
/// whole and editors can map entities back to the file's objects.
///
/// <para>Geometry becomes <see cref="MapBrushComponent"/> entities, lanes <see cref="LaneTrackComponent"/>, zones
/// <see cref="FreeRoamZoneComponent"/>, spawns <see cref="SpawnPointComponent"/>; props and format-1 entity groups are spawned
/// from their prototypes. Enemy and item spawns are populated when <c>spawnCharacters</c> is set (the authority does it:
/// single player or the server). Player spawns are only marked; whoever owns players picks one with <see cref="FindSpawn"/>.</para>
/// </summary>
public sealed class MapSystem : EntitySystem
{
    public const string DefaultPlayerPrototype = "PlayerCharacter";

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -150;

    private static readonly QueryDescription MapEntities = new QueryDescription().WithAll<MapEntityComponent>();
    private static readonly QueryDescription SpawnPoints = new QueryDescription().WithAll<SpawnPointComponent, TransformComponent>();
    private static readonly QueryDescription Characters = new QueryDescription().WithAll<MapEntityComponent, CombatMovementComponent, TransformComponent>();

    private readonly List<Entity> _scratch = new();
    private int _nextPlayerSpawn;

    public string CurrentMapId { get; private set; } = string.Empty;
    public string CurrentPath { get; private set; } = string.Empty;
    public MapDocument? Current { get; private set; }
    public bool IsLoaded => Current != null;

    /// <summary>Called for every entity the map spawns (the server registers NetIds through it).</summary>
    public Action<Entity>? EntitySpawned;

    // =========================================================================================================
    // Load / unload
    // =========================================================================================================

    /// <summary>Loads a map by id (file name in Assets/Maps) or path, replacing the current one.</summary>
    public bool Load(string idOrPath, bool spawnCharacters, out string error)
    {
        error = string.Empty;
        string? path = MapFiles.Resolve(idOrPath);
        if (path == null) { error = $"No map '{idOrPath}' in {MapFiles.EnsureDirectory()}."; return false; }
        if (!MapSerializer.TryLoad(path, out var doc, out error)) return false;
        Load(doc, Path.GetFileNameWithoutExtension(path), spawnCharacters);
        CurrentPath = path;
        return true;
    }

    public void Load(MapDocument doc, string mapId, bool spawnCharacters)
    {
        Unload();
        Current = doc;
        CurrentMapId = mapId;
        CurrentPath = string.Empty;
        _nextPlayerSpawn = 0;
        Instantiate(doc, mapId, spawnCharacters);
        var ev = new MapLoadedEvent(mapId, doc);
        EventBus.Send(ref ev);
        LogInfo($"Loaded map '{mapId}' ({doc.Geometry.Count} brushes, {doc.Lanes.Count} lanes, {doc.Zones.Count} zones, {doc.Spawns.Count} spawns, {doc.Props.Count} props).");
    }

    /// <summary>Despawns every entity of the current map (characters spawned on it included).</summary>
    public void Unload()
    {
        _scratch.Clear();
        Core.World.Query(in MapEntities, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
            if (Core.World.IsAlive(e)) DespawnEntity(e);
        var ev = new MapUnloadedEvent(CurrentMapId);
        Current = null;
        CurrentMapId = string.Empty;
        CurrentPath = string.Empty;
        EventBus.Send(ref ev);
    }

    /// <summary>Spawns every object of <paramref name="doc"/>; returns the spawned entities.</summary>
    public List<Entity> Instantiate(MapDocument doc, string mapId, bool spawnCharacters)
    {
        var spawned = new List<Entity>();

        for (int i = 0; i < doc.Geometry.Count; i++)
            spawned.Add(SpawnBrush(doc.Geometry[i], mapId, i));

        for (int i = 0; i < doc.Lanes.Count; i++)
        {
            var l = doc.Lanes[i];
            var e = NewEntity(mapId, MapObjectKind.Lane, i, l.Position, MapMath.Yaw(l.Yaw), Vector3.One);
            AddComponent(e, new LaneTrackComponent { LaneCount = Math.Max(1, l.LaneCount), LaneWidth = MathF.Max(0.1f, l.LaneWidth), HalfLength = MathF.Max(0f, l.HalfLength), EndMin = l.EndMin, EndMax = l.EndMax });
            spawned.Add(e);
        }

        for (int i = 0; i < doc.Zones.Count; i++)
        {
            var z = doc.Zones[i];
            var e = NewEntity(mapId, MapObjectKind.Zone, i, z.Position, MapMath.Yaw(z.Yaw), Vector3.One);
            AddComponent(e, new FreeRoamZoneComponent { HalfExtents = Vector3.Max(z.HalfExtents, new Vector3(0.1f)) });
            spawned.Add(e);
        }

        for (int i = 0; i < doc.Spawns.Count; i++)
        {
            var s = doc.Spawns[i];
            var e = NewEntity(mapId, MapObjectKind.Spawn, i, s.Position, MapMath.Yaw(s.Yaw), Vector3.One);
            AddComponent(e, new SpawnPointComponent { Kind = s.Kind, Team = s.Team, Prototype = s.Prototype ?? string.Empty, SpawnId = s.Id ?? string.Empty });
            spawned.Add(e);
        }

        var loader = new MapLoader(Core.World, Proto);
        for (int i = 0; i < doc.Props.Count; i++)
        {
            var p = doc.Props[i];
            if (string.IsNullOrWhiteSpace(p.Proto)) continue;
            var e = Proto.SpawnFromPrototype(p.Proto, p.Components.Count > 0 ? loader.ParseComponentOverrides(p.Components) : null);
            if (!Core.World.IsAlive(e)) { LogWarning($"Map '{mapId}': prop '{p.Id}' has unknown prototype '{p.Proto}'."); continue; }
            Place(e, p.Position, MapMath.Euler(p.Rotation), p.Scale == Vector3.Zero ? Vector3.One : p.Scale);
            Tag(e, mapId, MapObjectKind.Prop, i);
            spawned.Add(e);
        }

        if (doc.Entities.Count > 0)
        {
            int index = 0;
            foreach (var e in loader.LoadGroups(doc.Entities).Values)
            {
                if (!Core.World.IsAlive(e)) continue;
                Tag(e, mapId, MapObjectKind.Entity, index++);
                spawned.Add(e);
            }
        }

        if (spawnCharacters)
        {
            foreach (var s in doc.Spawns)
            {
                if (s.Kind == SpawnKind.Player) continue;
                if (string.IsNullOrWhiteSpace(s.Prototype)) { LogWarning($"Map '{mapId}': {s.Kind} spawn '{s.Id}' has no prototype."); continue; }
                var e = SpawnCharacter(s.Prototype, s.Position, s.Yaw, playerControlled: false, mapId);
                if (Core.World.IsAlive(e)) spawned.Add(e);
            }
        }

        foreach (var e in spawned) EntitySpawned?.Invoke(e);
        return spawned;
    }

    public Entity SpawnBrush(MapBrush b, string mapId, int index)
    {
        var e = NewEntity(mapId, MapObjectKind.Brush, index, b.Position, b.Orientation, Vector3.One);
        AddComponent(e, new MapBrushComponent
        {
            Size = Vector3.Max(b.Size, new Vector3(0.01f)),
            Color = b.Color,
            Collide = b.Collide,
            Visible = b.Visible,
            Tag = b.Tag
        });
        return e;
    }

    // =========================================================================================================
    // Spawns
    // =========================================================================================================

    public readonly record struct SpawnSite(Vector3D<double> Position, float YawDegrees, string Prototype, int Team);

    /// <summary>
    /// The next spawn of <paramref name="kind"/> (round robin across calls for players). Falls back to the map origin
    /// (2 m up) when the map has none, so a map without spawns is still playable.
    /// </summary>
    public SpawnSite FindSpawn(SpawnKind kind = SpawnKind.Player)
    {
        var found = new List<(int Order, SpawnSite Site)>();
        Core.World.Query(in SpawnPoints, (Entity e, ref SpawnPointComponent s, ref TransformComponent t) =>
        {
            if (s.Kind != kind) return;
            Vector3 f = Vector3.Transform(Vector3.UnitZ, t.Rotation);
            int order = e.Has<MapEntityComponent>() ? e.Get<MapEntityComponent>().Index : int.MaxValue;
            found.Add((order, new SpawnSite(t.Position, MathF.Atan2(f.X, f.Z) * 180f / MathF.PI, s.Prototype ?? string.Empty, s.Team)));
        });
        // File order, so "the first player spawn" is the first one written.
        var sites = found.OrderBy(x => x.Order).Select(x => x.Site).ToList();
        if (sites.Count == 0) return new SpawnSite(new Vector3D<double>(0, 2, 0), 0f, string.Empty, 0);
        var site = sites[_nextPlayerSpawn % sites.Count];
        if (kind == SpawnKind.Player) _nextPlayerSpawn++;
        return site;
    }

    /// <summary>Spawns a character prototype standing at a point, facing <paramref name="yawDegrees"/>.</summary>
    public Entity SpawnCharacter(string prototype, Vector3 position, float yawDegrees, bool playerControlled, string? mapId = null)
    {
        var e = Proto.SpawnFromPrototype(prototype);
        if (!Core.World.IsAlive(e)) { LogError($"Cannot spawn character: unknown prototype '{prototype}'."); return Entity.Null; }
        Place(e, position, MapMath.Yaw(yawDegrees), null);
        if (e.Has<CombatMovementComponent>())
        {
            ref var m = ref e.Get<CombatMovementComponent>();
            m.PlayerControlled = playerControlled;
            m.Initialized = false;
        }
        Tag(e, mapId ?? CurrentMapId, MapObjectKind.Spawned, -1);
        var ev = new CharacterSpawnedEvent(e, prototype, playerControlled);
        EventBus.Send(ref ev);
        return e;
    }

    public Entity SpawnCharacter(string prototype, Vector3D<double> position, float yawDegrees, bool playerControlled, string? mapId = null) =>
        SpawnCharacter(prototype, position.ToFloat(), yawDegrees, playerControlled, mapId);

    // =========================================================================================================
    // Kill height
    // =========================================================================================================

    public override void Update(float deltaTime)
    {
        if (Current == null || Current.Meta.KillHeight == 0f) return;
        float kill = Current.Meta.KillHeight;
        _scratch.Clear();
        Core.World.Query(in Characters, (Entity e, ref TransformComponent t) => { if (t.Position.Y < kill) _scratch.Add(e); });
        foreach (var e in _scratch)
        {
            bool player = e.Get<CombatMovementComponent>().PlayerControlled;
            var site = FindSpawn(player ? SpawnKind.Player : SpawnKind.Enemy);
            Place(e, site.Position.ToFloat(), MapMath.Yaw(site.YawDegrees), null);
            ref var m = ref e.Get<CombatMovementComponent>();
            m.Velocity = Vector3.Zero;
            m.Initialized = false;
            LogInfo($"#{e.Id} fell below the kill height ({kill} m) and was respawned.");
        }
    }

    // =========================================================================================================
    // Helpers
    // =========================================================================================================

    private Entity NewEntity(string mapId, MapObjectKind kind, int index, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        var e = SpawnEntity();
        AddComponent(e, new TransformComponent { Position = position.ToDouble(), Rotation = rotation, Scale = scale, WorldMatrix = Matrix4X4<double>.Identity });
        AddComponent(e, new TransformDirtyComponent());
        AddComponent(e, new MapEntityComponent { MapId = mapId, Kind = kind, Index = index });
        return e;
    }

    private void Tag(Entity e, string mapId, MapObjectKind kind, int index)
    {
        if (!e.Has<MapEntityComponent>()) AddComponent(e, new MapEntityComponent { MapId = mapId, Kind = kind, Index = index });
        else e.Get<MapEntityComponent>() = new MapEntityComponent { MapId = mapId, Kind = kind, Index = index };
    }

    /// <summary>Moves an entity's Transform (adding one if missing) and marks it dirty.</summary>
    public void Place(Entity e, Vector3 position, Quaternion rotation, Vector3? scale)
    {
        if (!e.Has<TransformComponent>()) AddComponent(e, new TransformComponent());
        ref var t = ref e.Get<TransformComponent>();
        t.Position = position.ToDouble();
        t.Rotation = Quaternion.Normalize(rotation);
        if (scale is { } s) t.Scale = s;
        if (!e.Has<TransformDirtyComponent>()) AddComponent(e, new TransformDirtyComponent());
    }
}

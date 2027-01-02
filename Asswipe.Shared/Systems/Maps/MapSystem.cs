using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Systems.Maps;

/// <summary>
/// Loads <see cref="MapDocument"/>s into the world and unloads them again (client single player, the Map Editor, the
/// dedicated server). Every spawned entity carries a <see cref="MapEntityComponent"/> with its uid, so the map can be
/// dropped as a whole and editors can map entities back to the file.
///
/// <para>Whoever runs the map (single player, the server) has <see cref="MapInitEvent"/> raised on every entity once all
/// of them exist; that is when spawn points fill. Player spawns are only marked; whoever owns players picks one with
/// <see cref="FindSpawn"/>.</para>
/// </summary>
public sealed class MapSystem : EntitySystem
{
    public const string DefaultPlayerPrototype = "PlayerCharacter";

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -150;

    private static readonly QueryDescription MapEntities = new QueryDescription().WithAll<MapEntityComponent>();
    /// <summary>What comes to be while a map is played, and isn't marked as a part of it.</summary>
    private static readonly QueryDescription Made = new QueryDescription().WithAny<ItemComponent, FloorItemComponent, ArmorPieceComponent, BuildMaterialComponent, BuildPartComponent, HullCageComponent, FrameGraphComponent, MachineComponent, GravityBoxComponent>();
    private static readonly QueryDescription SpawnPoints = new QueryDescription().WithAll<SpawnPointComponent, TransformComponent>();
    private static readonly QueryDescription Characters = new QueryDescription().WithAll<MapEntityComponent, CombatMovementComponent, TransformComponent>();

    private readonly List<Entity> _scratch = new();
    private int _nextPlayerSpawn;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ChairSystem _chairs = default!;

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
    public bool Load(string idOrPath, bool mapInit, out string error)
    {
        error = string.Empty;
        string? path = MapFiles.Resolve(idOrPath);
        if (path == null) { error = $"No map '{idOrPath}' in {MapFiles.EnsureDirectory()}."; return false; }
        if (!MapSerializer.TryLoad(path, out var doc, out error)) return false;
        Load(doc, Path.GetFileNameWithoutExtension(path), mapInit);
        CurrentPath = path;
        return true;
    }

    /// <summary>Loads a map beside the current one, as a space with its middle at <paramref name="origin"/> (see
    /// <see cref="Asswipe.Shared.Systems.Space.SpaceSystem"/>).</summary>
    public bool LoadInto(string idOrPath, Vector3D<double> origin, int slot, bool mapInit, out string error)
    {
        string? path = MapFiles.Resolve(idOrPath);
        if (path == null) { error = $"No map '{idOrPath}' in {MapFiles.EnsureDirectory()}."; return false; }
        if (!MapSerializer.TryLoad(path, out var doc, out error)) return false;
        string mapId = Path.GetFileNameWithoutExtension(path);
        var parentChain = string.IsNullOrEmpty(CurrentMapId) ? Array.Empty<string>() : new[] { CurrentMapId };
        if (parentChain.Length > 0 && !MapDependencyGuard.ValidateEmbed(parentChain, mapId, doc, Proto, out error))
        {
            LogWarning($"Blocked MapSpace '{mapId}': {error}");
            return false;
        }
        var spawned = Instantiate(doc, mapId, mapInit, origin, slot);
        LogInfo($"Loaded map '{mapId}' as space {slot} ({spawned.Count} of {doc.Entities.Count} entities).");
        return true;
    }

    public List<Entity> Load(MapDocument doc, string mapId, bool mapInit)
    {
        Unload();
        Current = doc;
        CurrentMapId = mapId;
        CurrentPath = string.Empty;
        _nextPlayerSpawn = 0;
        var spawned = Instantiate(doc, mapId, mapInit);
        var ev = new MapLoadedEvent(mapId, doc);
        EventBus.Send(ref ev);
        LogInfo($"Loaded map '{mapId}' ({spawned.Count} of {doc.Entities.Count} entities).");
        return spawned;
    }

    /// <summary>Spawns one more entity of the current map, as loading it would have. Nothing in it comes to life.</summary>
    public Entity SpawnEntry(MapEntity entry)
    {
        var e = Proto.SpawnMapEntity(entry);
        if (e == Entity.Null || !e.IsAlive()) { LogWarning($"Map '{CurrentMapId}': entity {entry.Uid} has unknown prototype '{entry.Proto}'."); return Entity.Null; }
        if (e.Has<TransformComponent>() && !e.Has<TransformDirtyComponent>()) AddComponent(e, new TransformDirtyComponent());
        ResolveSpawnPose(e, openIfNeeded: false);
        Tag(e, CurrentMapId, entry.Uid);
        EntitySpawned?.Invoke(e);
        return e;
    }

    /// <summary>What must outlive the map, such as what an editor's ghost holds. Null keeps nothing.</summary>
    public Predicate<Entity>? Keeps;

    /// <summary>Despawns every entity of the current map, characters spawned on it included, and whatever was dropped or built there.</summary>
    public void Unload()
    {
        _scratch.Clear();
        Core.World.Query(in MapEntities, (Entity e) => _scratch.Add(e));
        Core.World.Query(in Made, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
            if (Core.World.IsAlive(e) && Keeps?.Invoke(e) != true) DespawnEntity(e);
        var ev = new MapUnloadedEvent(CurrentMapId);
        Current = null;
        CurrentMapId = string.Empty;
        CurrentPath = string.Empty;
        EventBus.Send(ref ev);
    }

    /// <summary>
    /// Spawns every entity of <paramref name="doc"/> in uid order and returns them; with <paramref name="mapInit"/>,
    /// <see cref="MapInitEvent"/> is then raised on each.
    /// </summary>
    public List<Entity> Instantiate(MapDocument doc, string mapId, bool mapInit, Vector3D<double> origin = default, int slot = 0, Action<Entity>? dress = null) =>
        Instantiate(doc, mapId, mapInit, new StampPlace(origin, Quaternion.Identity, 0), slot, own: true, dress);

    /// <summary>Puts a copy of a level somewhere: into a space that is there, or, with <paramref name="own"/>, as the one thing in <paramref name="slot"/>.</summary>
    /// <param name="dress">Gets the settings entity of its own space before anyone hears of it.</param>
    public List<Entity> Stamp(MapDocument level, string mapId, bool mapInit, in StampPlace place, int slot, bool own, Action<Entity>? dress = null) =>
        Instantiate(level, mapId, mapInit, place, slot, own, dress);

    private List<Entity> Instantiate(MapDocument doc, string mapId, bool mapInit, in StampPlace place, int slot, bool own, Action<Entity>? dress)
    {
        var spawned = new List<Entity>();
        var origin = place.At;
        bool stamped = place.Stamp != 0;
        Quaternion? turn = place.Turn.IsIdentity ? null : place.Turn;

        foreach (var entry in doc.Entities.OrderBy(e => e.Uid))
        {
            if (stamped && !LevelStamping.Keeps(Proto, entry, own)) continue;
            // Prevent chained map dependencies: embedded maps/crafts (stamped or non-root space slot) never instantiate nested LevelStamp or MapSpace references.
            if ((stamped || slot != 0) && MapDependencyGuard.IsMapReference(entry, Proto)) continue;
            var e = Proto.SpawnMapEntity(entry, origin, turn);
            if (e == Entity.Null || !Core.World.IsAlive(e)) { LogWarning($"Map '{mapId}': entity {entry.Uid} has unknown prototype '{entry.Proto}'."); continue; }
            if (e.Has<MapInfoComponent>()) MakeSpace(e, origin, slot);
            else if (slot != 0 && e.Has<PlanetComponent>() && !e.Has<InSpaceComponent>()) AddComponent(e, new InSpaceComponent { Slot = slot });
            if (e.Has<TransformComponent>() && !e.Has<TransformDirtyComponent>()) AddComponent(e, new TransformDirtyComponent());
            Tag(e, mapId, entry.Uid, place.Stamp);
            spawned.Add(e);
        }

        if (own && spawned.All(e => !e.Has<SpaceComponent>())) spawned.Add(MakeSpace(Proto.SpawnFromPrototype(MapDocument.SettingsPrototype), origin, slot, mapId, place.Stamp));
        if (own && dress != null) dress(spawned.First(e => e.Has<SpaceComponent>()));
        _spaces.Look();
        // Resolve planetary lat/lon/height spawn points once planet entities & spaces exist.
        foreach (var e in spawned) ResolveSpawnPose(e, openIfNeeded: mapInit);
        foreach (var e in spawned) EntitySpawned?.Invoke(e);

        if (mapInit)
        {
            foreach (var e in spawned)
            {
                var init = new MapInitEvent(mapId);
                EventBus.Raise(e, ref init);
            }
        }
        return spawned;
    }

    /// <summary>A map's settings entity stands for the space the map fills.</summary>
    private Entity MakeSpace(Entity settings, Vector3D<double> origin, int slot, string? mapId = null, int stamp = 0)
    {
        if (mapId != null) Tag(settings, mapId, 0, stamp);
        if (!settings.Has<SpaceComponent>()) AddComponent(settings, new SpaceComponent());
        settings.Get<SpaceComponent>().Slot = slot;
        if (!settings.Has<TransformComponent>()) AddComponent(settings, new TransformComponent());
        settings.Get<TransformComponent>().Position = origin;
        return settings;
    }

    /// <summary>Enemy and item spawn points place their prototype when the map initializes.</summary>
    [Event]
    public void OnSpawnPointInit(Entity<SpawnPointComponent> ent, ref MapInitEvent ev)
    {
        var spawn = ent.Comp;
        if (spawn.Kind == SpawnKind.Player) return;
        int uid = ent.Owner.Has<MapEntityComponent>() ? ent.Owner.Get<MapEntityComponent>().Uid : 0;
        if (string.IsNullOrWhiteSpace(spawn.Prototype)) { LogWarning($"Map '{ev.MapId}': {spawn.Kind} spawn {uid} has no prototype."); return; }
        ResolveSpawnPose(ent.Owner, openIfNeeded: true);
        var t = ent.Owner.Get<TransformComponent>();
        var e = SpawnCharacter(spawn.Prototype, t.Position, YawOf(t.Rotation), playerControlled: false, ev.MapId);
        if (e == Entity.Null) return;
        if (ent.Owner.Has<MapEntityComponent>()) e.Get<MapEntityComponent>().Stamp = ent.Owner.Get<MapEntityComponent>().Stamp;
        EntitySpawned?.Invoke(e);
    }

    /// <summary>If <paramref name="e"/> is a planet-anchored spawn point (<see cref="SpawnPointComponent.On"/> set), resolves its world Transform.</summary>
    private void ResolveSpawnPose(Entity e, bool openIfNeeded)
    {
        if (!e.IsAlive() || !e.Has<SpawnPointComponent>()) return;
        var s = e.Get<SpawnPointComponent>();
        if (string.IsNullOrWhiteSpace(s.On)) return;
        var bodies = Core.SystemRegistry.GetSystem<SolarBodySystem>();
        if (bodies != null && bodies.TrySurfacePose(s.On, s.Latitude, s.Longitude, s.Height, s.Heading, out _, out var at, out var turn, openIfNeeded))
            Place(e, at, turn);
    }

    private static float YawOf(Quaternion rotation)
    {
        // Headings are measured round whichever way is up there: a stamped level can lie anywhere on a planet.
        Vector3 f = Vector3.Transform(Vector3.UnitZ, rotation), up = Vector3.Transform(Vector3.UnitY, rotation);
        return (up.Y > 0.999999f ? MathF.Atan2(f.X, f.Z) : CombatMovementSystem.YawOf(up, f)) * 180f / MathF.PI;
    }

    // =========================================================================================================
    // Spawns
    // =========================================================================================================

    public readonly record struct SpawnSite(Vector3D<double> Position, float YawDegrees, string Prototype, int Team);

    /// <summary>
    /// The next spawn of <paramref name="kind"/> (round robin across calls for players). Falls back to the map origin
    /// (2 m up) when the map has none, so a map without spawns is still playable. <paramref name="slot"/> is the space to look in,
    /// and <paramref name="stamp"/> the stamped level: the map's own spawns are never those of a level stamped into it.
    /// </summary>
    public SpawnSite FindSpawn(SpawnKind kind = SpawnKind.Player, int slot = 0, int stamp = 0)
    {
        var found = new List<(int Order, SpawnSite Site)>();
        var bodies = Core.SystemRegistry.GetSystem<SolarBodySystem>();
        Core.World.Query(in SpawnPoints, (Entity e, ref SpawnPointComponent s, ref TransformComponent t) =>
        {
            if (s.Kind != kind) return;
            var pos = t.Position;
            var rot = t.Rotation;
            int spawnSlot = _spaces.SlotAt(pos);
            if (!string.IsNullOrWhiteSpace(s.On) && bodies != null &&
                bodies.TrySurfacePose(s.On, s.Latitude, s.Longitude, s.Height, s.Heading, out int bodySlot, out var at, out var turn, openIfNeeded: stamp == 0 && slot == 0))
            {
                (pos, rot, spawnSlot) = (at, turn, bodySlot);
                Place(e, pos, rot);
            }
            bool matches = stamp != 0
                ? StampOf(e) == stamp
                : (spawnSlot == slot || (slot == 0 && !string.IsNullOrWhiteSpace(s.On) && StampOf(e) == 0)) && !(slot == 0 && StampOf(e) != 0);
            if (!matches) return;
            int order = e.Has<MapEntityComponent>() ? e.Get<MapEntityComponent>().Uid : int.MaxValue;
            found.Add((order, new SpawnSite(pos, YawOf(rot), s.Prototype ?? string.Empty, s.Team)));
        });
        // Uid order, so "the first player spawn" is the oldest one.
        var sites = found.OrderBy(x => x.Order).Select(x => x.Site).ToList();
        if (sites.Count == 0) return new SpawnSite(_spaces.Map.Middle(slot) + new Vector3D<double>(0, 2, 0), 0f, string.Empty, 0);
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
        Tag(e, mapId ?? CurrentMapId, 0);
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
        if (Current == null) return;
        _scratch.Clear();
        Core.World.Query(in Characters, (Entity e, ref TransformComponent t) =>
        {
            float kill = _spaces.InfoAt(t.Position).KillHeight;
            if (kill != 0f && t.Position.Y - _spaces.Map.Middle(_spaces.SlotAt(t.Position)).Y < kill) _scratch.Add(e);
        });
        foreach (var e in _scratch)
        {
            _chairs.GetUp(e);
            bool player = e.Get<CombatMovementComponent>().PlayerControlled;
            var site = FindSpawn(player ? SpawnKind.Player : SpawnKind.Enemy, _spaces.SlotAt(e.Get<TransformComponent>().Position));
            Place(e, site.Position.ToFloat(), MapMath.Yaw(site.YawDegrees), null);
            ref var m = ref e.Get<CombatMovementComponent>();
            m.Velocity = Vector3.Zero;
            m.Initialized = false;
            LogInfo($"#{e.Id} fell below the kill height and was respawned.");
        }
    }

    // =========================================================================================================
    // Helpers
    // =========================================================================================================

    /// <summary>Makes something that was put into the world while playing a part of the current map, so it goes when the map does.</summary>
    /// <param name="with">What it came with: it goes when that one's stamp does, too.</param>
    public void Adopt(Entity e, Entity? with = null)
    {
        if (!e.Has<MapEntityComponent>()) Tag(e, CurrentMapId, 0, with is { } other ? StampOf(other) : 0);
    }

    private void Tag(Entity e, string mapId, int uid, int stamp = 0)
    {
        var tag = new MapEntityComponent { MapId = mapId, Uid = uid, Stamp = stamp };
        if (!e.Has<MapEntityComponent>()) AddComponent(e, tag);
        else e.Get<MapEntityComponent>() = tag;
    }

    /// <summary>The number of the stamp something came with, or 0.</summary>
    public static int StampOf(Entity e) => e.Has<MapEntityComponent>() ? e.Get<MapEntityComponent>().Stamp : 0;

    /// <summary>Moves an entity's Transform (adding one if missing) and marks it dirty.</summary>
    public void Place(Entity e, Vector3 position, Quaternion rotation, Vector3? scale) => Place(e, position.ToDouble(), rotation, scale);

    public void Place(Entity e, in Vector3D<double> position, Quaternion rotation, Vector3? scale = null)
    {
        if (!e.Has<TransformComponent>()) AddComponent(e, new TransformComponent());
        ref var t = ref e.Get<TransformComponent>();
        t.Position = position;
        t.Rotation = Quaternion.Normalize(rotation);
        if (scale is { } s) t.Scale = s;
        if (!e.Has<TransformDirtyComponent>()) AddComponent(e, new TransformDirtyComponent());
    }
}


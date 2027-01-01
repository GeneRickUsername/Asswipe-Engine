using System.Collections.Concurrent;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Nature;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Asswipe.Systems.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ground;

/// <summary>
/// Streams Bepu static colliders (tree trunk capsules &amp; boulder spheres) in a 40 m window around characters and 6 m
/// around awake physics bodies — mirroring <see cref="GroundColliderSystem"/> and sharing the exact deterministic
/// <see cref="PlanetFoliage"/> scatter + <see cref="FoliageOverrideStore"/> so felled/removed trees lose collision immediately.
/// </summary>
public sealed class FoliageColliderSystem : EntitySystem
{
    private const double AroundCharacter = 40.0;
    private const double AroundBody = 6.0;
    private const float Kept = 5f;
    private const int MostPerFrame = 2;

    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    private static readonly QueryDescription Characters = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private sealed class ColliderCell
    {
        public readonly List<StaticHandle> Handles = [];
        public bool Built;
        public float Unused;
        public int OverrideVersion;
        public int ZoneFingerprint;
    }

    private readonly Dictionary<(Entity Planet, FoliageCellKey Key), ColliderCell> _cells = new();
    private readonly ConcurrentQueue<(Entity Planet, FoliageCellKey Key, List<FoliageInstance> Instances, int OverrideVer, int ZoneFp)> _done = new();
    private readonly List<(Entity, FoliageCellKey)> _expired = [];
    private readonly HashSet<(int X, int Y, int Z)> _visitedCells = new();
    private readonly Dictionary<Entity, (FoliageZoneSnapshot Zones, int Frame)> _zoneCache = new();
    private Dictionary<string, FoliageSpeciesPrototype>? _species;
    private int _frameTick;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>Total active static foliage/boulder colliders currently registered in Bepu.</summary>
    public int SolidCount { get; private set; }

    public override void Update(float deltaTime)
    {
        _frameTick++;
        EnsureSpecies();
        if (_species == null || _species.Count == 0) return;

        for (int i = 0; i < MostPerFrame && _done.TryDequeue(out var done); i++)
            AttachCell(done.Planet, done.Key, done.Instances, done.OverrideVer, done.ZoneFp);

        foreach (var cell in _cells.Values) cell.Unused += deltaTime;

        _visitedCells.Clear();
        Core.World.Query(in Characters, (ref TransformComponent t) =>
        {
            var c = ((int)Math.Floor(t.Position.X * 0.03125), (int)Math.Floor(t.Position.Y * 0.03125), (int)Math.Floor(t.Position.Z * 0.03125));
            if (_visitedCells.Add(c)) RequestAround(t.Position, AroundCharacter);
        });

        _visitedCells.Clear();
        bool checkSleeping = (_frameTick % 30) == 0;
        var sets = _physics.Simulation.Bodies.Sets;
        for (int s = 0; s < sets.Length; s++)
        {
            if (s > 0 && !checkSleeping) break;
            ref var set = ref sets[s];
            if (!set.Allocated) continue;
            for (int i = 0; i < set.Count; i++)
            {
                var pos = _physics.Places.Out(set.SolverStates[i].Motion.Pose.Position);
                var c = ((int)Math.Floor(pos.X * 0.25), (int)Math.Floor(pos.Y * 0.25), (int)Math.Floor(pos.Z * 0.25));
                if (_visitedCells.Add(c)) RequestAround(pos, AroundBody);
            }
        }

        _expired.Clear();
        foreach (var (key, cell) in _cells)
        {
            if (!cell.Built) continue;
            bool dead = !Core.World.IsAlive(key.Planet);
            bool overrideChanged = !dead && _ground.FoliageOverridesOf(key.Planet.Get<PlanetComponent>().Seed).Version != cell.OverrideVersion;
            if (dead || cell.Unused > Kept || overrideChanged)
                _expired.Add(key);
        }

        for (int i = 0; i < _expired.Count; i++)
        {
            var key = _expired[i];
            var cell = _cells[key];
            for (int h = 0; h < cell.Handles.Count; h++)
            {
                _bepu.RemoveStatic(cell.Handles[h]);
                SolidCount--;
            }
            _cells.Remove(key);
        }
    }

    private void RequestAround(in Vector3D<double> at, double around)
    {
        if (!double.IsFinite(at.X + at.Y + at.Z)) return;
        var point = at;
        int slot = _spaces.SlotAt(point);
        for (int depth = 0; depth < Asswipe.Shared.Data.Space.SpaceMap.Most; depth++)
        {
            int parent = _ships.Around(slot);
            if (parent < 0) break;
            if (!_ships.Between(slot, parent, out var pose)) return;
            point = pose.Of(point);
            slot = parent;
        }

        if (_ground.Nearest(point, out var frame) is var planet && planet == Entity.Null) return;
        var settings = planet.Get<PlanetComponent>();
        var ground = _ground.Soon(settings);
        if (ground == null) return;

        var from = frame.In(point);
        double height = from.Length - ground.Radius;
        if (height > ground.Highest + around + 20.0 || height < ground.Lowest - around) return;

        var (side, x, y) = CubeSphere.Place(from / from.Length);
        int n = PlanetFoliage.CellsPerSide(ground, PlanetFoliage.TierMacro);
        double reach = around / (ground.Radius * Math.PI * 0.5) * n;
        double tx = (x + 1.0) * 0.5 * n;
        double ty = (y + 1.0) * 0.5 * n;

        var zones = GetZones(planet, frame);
        var overrides = _ground.FoliageOverridesOf(settings.Seed);
        int overVer = overrides.Version;
        int zoneFp = zones.Fingerprint;

        for (int i = (int)Math.Floor(tx - reach); i <= (int)Math.Floor(tx + reach); i++)
        for (int k = (int)Math.Floor(ty - reach); k <= (int)Math.Floor(ty + reach); k++)
        {
            int cs = side, cx = i, cy = k;
            if (i < 0 || k < 0 || i >= n || k >= n)
            {
                var (ws, px, py) = CubeSphere.Place(CubeSphere.Direction(side, (i + 0.5) * 2.0 / n - 1.0, (k + 0.5) * 2.0 / n - 1.0));
                cs = ws;
                cx = Math.Clamp((int)((px + 1.0) * 0.5 * n), 0, n - 1);
                cy = Math.Clamp((int)((py + 1.0) * 0.5 * n), 0, n - 1);
            }

            var cellKey = new FoliageCellKey(PlanetFoliage.TierMacro, cs, cx, cy);
            if (_cells.TryGetValue((planet, cellKey), out var existing))
            {
                existing.Unused = 0f;
                continue;
            }

            _cells[(planet, cellKey)] = new ColliderCell { OverrideVersion = overVer, ZoneFingerprint = zoneFp };
            var biomes = settings.BiomeList.Select(id => Proto.TryIndex<BiomePrototype>(id.Id!)).Where(b => b != null).Cast<BiomePrototype>().ToArray();
            int seed = settings.Seed;
            float relief = settings.MaxElevationInMeters;
            float sea = settings.WaterLevelRatio;
            var spDict = _species!;

            Task.Run(() =>
            {
                var scattered = PlanetFoliage.ScatterCell(ground, seed, relief, sea, biomes, spDict, cellKey, zones, overrides);
                _done.Enqueue((planet, cellKey, scattered, overVer, zoneFp));
            });
        }
    }

    private void AttachCell(Entity planet, FoliageCellKey key, List<FoliageInstance> instances, int overVer, int zoneFp)
    {
        if (!_cells.TryGetValue((planet, key), out var cell) || !Core.World.IsAlive(planet))
        {
            _cells.Remove((planet, key));
            return;
        }

        var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());
        for (int i = 0; i < instances.Count; i++)
        {
            var inst = instances[i];
            if (!_species!.TryGetValue(inst.SpeciesId, out var sp) || sp.ColliderKind == FoliageColliderKind.None) continue;

            var worldRot = Quaternion.Normalize(frame.TurnFloat * inst.PlanetLocalRot);
            var upWorld = Vector3.Transform(Vector3.UnitY, worldRot);

            TypedIndex shape;
            Vector3D<double> centerWorld;

            if (sp.ColliderKind == FoliageColliderKind.TrunkCapsule)
            {
                float r = MathF.Max(0.10f, sp.ColliderRadius * inst.Scale);
                float h = MathF.Max(0.5f, sp.ColliderHeight * inst.Scale);
                shape = _physics.Simulation.Shapes.Add(new Capsule(r, h));
                centerWorld = frame.Out(inst.PlanetLocalPos) + (upWorld * (h * 0.5f)).ToDouble();
            }
            else
            {
                float r = MathF.Max(0.25f, sp.ColliderRadius * inst.Scale);
                shape = _physics.Simulation.Shapes.Add(new Sphere(r));
                centerWorld = frame.Out(inst.PlanetLocalPos) + (upWorld * (r * 0.55f)).ToDouble();
            }

            var handle = _physics.Places.AddStatic(centerWorld, worldRot, shape);
            cell.Handles.Add(handle);
            SolidCount++;
        }

        cell.OverrideVersion = overVer;
        cell.ZoneFingerprint = zoneFp;
        cell.Built = true;
    }

    private FoliageZoneSnapshot GetZones(Entity planet, in PlanetFrame frame)
    {
        if (_zoneCache.TryGetValue(planet, out var cached) && _frameTick - cached.Frame < 20)
            return cached.Zones;
        var snap = _ground.BuildFoliageZones(planet, frame);
        _zoneCache[planet] = (snap, _frameTick);
        return snap;
    }

    private void EnsureSpecies()
    {
        if (_species != null && _species.Count > 0) return;
        var dict = new Dictionary<string, FoliageSpeciesPrototype>(StringComparer.OrdinalIgnoreCase);
        foreach (var sp in Proto.EnumeratePrototypes<FoliageSpeciesPrototype>())
            if (!string.IsNullOrWhiteSpace(sp.ID)) dict[sp.ID] = sp;
        _species = dict;
    }
}

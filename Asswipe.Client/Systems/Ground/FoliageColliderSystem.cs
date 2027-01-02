using System.Collections.Concurrent;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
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
using Silk.NET.Assimp;
using Silk.NET.Maths;
using Quaternion = System.Numerics.Quaternion;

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
        public readonly List<TypedIndex> Shapes = [];
        public bool Built;
        public float Unused;
        public int OverrideVersion;
        public int ZoneFingerprint;
        public int SpeciesVersion;
    }

    private sealed record SpeciesMeshFit(Vector3[]? HullPoints, Vector3 TrunkCenterLocal, Quaternion TrunkTiltLocal, float TrunkRadius, float TrunkLength);

    private readonly Dictionary<(Entity Planet, FoliageCellKey Key), ColliderCell> _cells = new();
    private readonly ConcurrentQueue<(Entity Planet, FoliageCellKey Key, List<FoliageInstance> Instances, int OverrideVer, int ZoneFp)> _done = new();
    private readonly List<(Entity, FoliageCellKey)> _expired = [];
    private readonly HashSet<(int X, int Y, int Z)> _visitedCells = new();
    private readonly Dictionary<Entity, (FoliageZoneSnapshot Zones, int Frame)> _zoneCache = new();
    private readonly Dictionary<string, SpeciesMeshFit> _meshFits = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, FoliageSpeciesPrototype>? _species;
    private Assimp? _assimp;
    private int _frameTick, _speciesVersion;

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
            bool zoneChanged = !dead && GetZones(key.Planet, GroundSystem.FrameOf(key.Planet.Get<TransformComponent>())).Fingerprint != cell.ZoneFingerprint;
            if (dead || cell.Unused > Kept || overrideChanged || zoneChanged || cell.SpeciesVersion != _speciesVersion)
                _expired.Add(key);
        }

        for (int i = 0; i < _expired.Count; i++)
        {
            var key = _expired[i];
            var cell = _cells[key];
            for (int h = 0; h < cell.Handles.Count; h++)
            {
                // _bepu.RemoveStatic already calls Simulation.Shapes.RemoveAndDispose on the static's shape!
                _bepu.RemoveStatic(cell.Handles[h]);
                SolidCount--;
            }
            _cells.Remove(key);
        }
    }

    /// <summary>A species was added or changed: everything gets its colliders anew.</summary>
    public void Reload()
    {
        _species = null;
        _meshFits.Clear();
        _speciesVersion++;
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

            _cells[(planet, cellKey)] = new ColliderCell { OverrideVersion = overVer, ZoneFingerprint = zoneFp, SpeciesVersion = _speciesVersion };
            var biomes = settings.BiomeList.Select(id => Proto.TryIndex<BiomePrototype>(id.Id!)).Where(b => b != null).Cast<BiomePrototype>().ToArray();
            int seed = settings.Seed;
            float relief = settings.MaxElevationInMeters;
            float sea = ground.SeaLevelRatio;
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
            var fit = GetOrBuildMeshFit(sp);

            TypedIndex shape;
            Vector3D<double> centerWorld;
            Quaternion shapeRot = worldRot;

            if (sp.ColliderKind == FoliageColliderKind.TrunkCapsule)
            {
                float r = MathF.Max(0.12f, fit.TrunkRadius * inst.Scale);
                float h = MathF.Max(0.5f, fit.TrunkLength * inst.Scale);
                shape = _physics.Simulation.Shapes.Add(new Capsule(r, h));
                centerWorld = frame.Out(inst.PlanetLocalPos) + Vector3.Transform(fit.TrunkCenterLocal * inst.Scale, worldRot).ToDouble();
                shapeRot = Quaternion.Normalize(worldRot * fit.TrunkTiltLocal);
            }
            else if (fit.HullPoints != null && fit.HullPoints.Length >= 4)
            {
                // Exact GLB ConvexHull scaled per instance -> matches every face, slope, and edge of boulders 1:1!
                var scaled = new Vector3[fit.HullPoints.Length];
                for (int p = 0; p < scaled.Length; p++) scaled[p] = fit.HullPoints[p] * inst.Scale;
                var hull = new ConvexHull(scaled, _physics.BufferPool, out var hullCenter);
                shape = _physics.Simulation.Shapes.Add(hull);
                centerWorld = frame.Out(inst.PlanetLocalPos) + Vector3.Transform(hullCenter, worldRot).ToDouble();
            }
            else
            {
                var upWorld = Vector3.Transform(Vector3.UnitY, worldRot);
                float r = MathF.Max(0.25f, sp.ColliderRadius * inst.Scale);
                shape = _physics.Simulation.Shapes.Add(new Sphere(r));
                centerWorld = frame.Out(inst.PlanetLocalPos) + (upWorld * (r * 0.55f)).ToDouble();
            }

            var handle = _physics.Places.AddStatic(centerWorld, shapeRot, shape);
            cell.Handles.Add(handle);
            cell.Shapes.Add(shape);
            SolidCount++;
        }

        cell.OverrideVersion = overVer;
        cell.ZoneFingerprint = zoneFp;
        cell.Built = true;
    }

    private unsafe SpeciesMeshFit GetOrBuildMeshFit(FoliageSpeciesPrototype sp)
    {
        if (_meshFits.TryGetValue(sp.ID, out var cached)) return cached;

        float fallbackR = MathF.Max(0.12f, sp.ColliderRadius);
        float fallbackH = MathF.Max(0.5f, sp.ColliderHeight);
        var fallback = new SpeciesMeshFit(null, new Vector3(0f, fallbackH * 0.5f, 0f), Quaternion.Identity, fallbackR, fallbackH);

        if (string.IsNullOrWhiteSpace(sp.ModelPath)) return _meshFits[sp.ID] = fallback;
        string path = System.IO.File.Exists(sp.ModelPath) ? sp.ModelPath : Path.Combine(AppContext.BaseDirectory, sp.ModelPath);
        if (!System.IO.File.Exists(path)) return _meshFits[sp.ID] = fallback;

        try
        {
            _assimp ??= Assimp.GetApi();
            Scene* scene = _assimp.ImportFile(path, (uint)PostProcessSteps.Triangulate);
            if (scene == null || scene->MNumMeshes == 0) return _meshFits[sp.ID] = fallback;
            try
            {
                float unitScale = path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) ? 0.01f : 1f;

                if (sp.ColliderKind == FoliageColliderKind.BoulderSphere)
                {
                    var pts = new List<Vector3>(128);
                    for (uint m = 0; m < scene->MNumMeshes; m++)
                    {
                        Silk.NET.Assimp.Mesh* part = scene->MMeshes[m];
                        var xf = SceneNodes.GlobalOf(scene, m);
                        for (uint k = 0; k < part->MNumVertices; k++)
                        {
                            var p = new Vector3(part->MVertices[k].X, part->MVertices[k].Y, part->MVertices[k].Z);
                            if (!xf.IsIdentity) p = Vector3.Transform(p, xf);
                            pts.Add(p * unitScale);
                        }
                    }
                    return _meshFits[sp.ID] = new SpeciesMeshFit(pts.ToArray(), Vector3.Zero, Quaternion.Identity, fallbackR, fallbackH);
                }

                // TrunkCapsule: measure the actual lower-to-mid bark trunk centerline & radius from mesh 0
                Silk.NET.Assimp.Mesh* bark = scene->MMeshes[0];
                var barkXf = SceneNodes.GlobalOf(scene, 0);
                var barkPts = new List<Vector3>((int)bark->MNumVertices);
                for (uint k = 0; k < bark->MNumVertices; k++)
                {
                    var p = new Vector3(bark->MVertices[k].X, bark->MVertices[k].Y, bark->MVertices[k].Z);
                    if (!barkXf.IsIdentity) p = Vector3.Transform(p, barkXf);
                    barkPts.Add(p * unitScale);
                }

                // Sample trunk centerline at base (Y in [0.1, 0.9]) and upper-mid trunk (Y in [2.2, min(h, 4.2)])
                static bool BandCenter(List<Vector3> pts, float yMin, float yMax, float maxR, out Vector3 center, out float medR)
                {
                    Vector3 sum = Vector3.Zero;
                    int cnt = 0;
                    for (int i = 0; i < pts.Count; i++)
                    {
                        var p = pts[i];
                        if (p.Y < yMin || p.Y > yMax) continue;
                        if (p.X * p.X + p.Z * p.Z > maxR * maxR) continue;
                        sum += p;
                        cnt++;
                    }
                    if (cnt < 3) { center = default; medR = 0f; return false; }
                    center = sum / cnt;
                    var rs = new List<float>(cnt);
                    for (int i = 0; i < pts.Count; i++)
                    {
                        var p = pts[i];
                        if (p.Y < yMin || p.Y > yMax) continue;
                        if (p.X * p.X + p.Z * p.Z > maxR * maxR) continue;
                        rs.Add(MathF.Sqrt((p.X - center.X) * (p.X - center.X) + (p.Z - center.Z) * (p.Z - center.Z)));
                    }
                    rs.Sort();
                    medR = rs[rs.Count / 2];
                    return true;
                }

                bool hasBot = BandCenter(barkPts, 0.05f, 1.0f, 1.2f, out var botC, out float botR);
                bool hasTop = BandCenter(barkPts, 1.8f, MathF.Min(fallbackH, 4.2f), 1.4f, out var topC, out float topR);

                Vector3 axis = Vector3.UnitY;
                Vector3 baseAnchor = hasBot ? new Vector3(botC.X, 0f, botC.Z) : Vector3.Zero;
                float fitR = fallbackR;
                if (hasBot && hasTop && topC.Y > botC.Y + 0.5f)
                {
                    Vector3 rawAxis = Vector3.Normalize(topC - botC);
                    if (rawAxis.Y > 0.75f) axis = rawAxis;
                    fitR = Math.Clamp(MathF.Max(fallbackR, (botR + topR) * 0.5f), 0.18f, 0.65f);
                }
                else if (hasBot)
                {
                    fitR = Math.Clamp(MathF.Max(fallbackR, botR * 0.85f), 0.18f, 0.65f);
                }

                // Build capsule tilt rotation from UnitY -> trunk axis
                Quaternion tilt = Quaternion.Identity;
                float dot = Vector3.Dot(Vector3.UnitY, axis);
                if (dot < 0.9999f)
                {
                    Vector3 cross = Vector3.Cross(Vector3.UnitY, axis);
                    if (cross.LengthSquared() > 1e-8f)
                        tilt = Quaternion.CreateFromAxisAngle(Vector3.Normalize(cross), MathF.Acos(Math.Clamp(dot, -1f, 1f)));
                }

                // Capsule total length is h + 2r; keep bottom hemisphere anchored near ground (baseAnchor + axis * (h*0.5))
                Vector3 center = baseAnchor + axis * (fallbackH * 0.5f);
                return _meshFits[sp.ID] = new SpeciesMeshFit(null, center, tilt, fitR, fallbackH);
            }
            finally
            {
                _assimp.FreeScene(scene);
            }
        }
        catch
        {
            return _meshFits[sp.ID] = fallback;
        }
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

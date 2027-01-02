using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Ground;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Asswipe.Systems.Physics;
using BepuPhysics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Maps;

/// <summary>
/// Materializes <see cref="SettlementComponent"/> entities into X-seamless trim-sheeted road ribbons, intersection hubs,
/// instanced modular architectural buildings, street props, Bepu static colliders, and foliage-clearing zones.
/// Rebuilds only when a settlement's road graph, style, seed, or anchored lot overrides change (zero per-frame cost once built).
/// </summary>
public sealed class SettlementSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private VulkanMaterialManager _materials = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private SolarBodySystem _bodies = default!;
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private MapSystem _maps = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -135;

    private static readonly QueryDescription Settlements = new QueryDescription().WithAll<SettlementComponent>();

    private sealed class BuiltSettlement
    {
        public ulong Hash;
        public bool GroundReady;
        public PlanetGround? GradedGround;
        public int GradeOwnerId;
        public SettlementPlanner.Plan Plan = new();
        public readonly List<House> Houses = new();
        public readonly List<Entity> Children = new();
        public readonly List<uint> DynamicMeshes = new();
        public readonly List<StaticHandle> Statics = new();
    }

    private readonly Dictionary<Entity, BuiltSettlement> _built = new();
    /// <summary>What a design looks like in one of its versions, shared by every house that stands like that.</summary>
    private sealed record HouseModel(uint MeshId, SettlementMeshBuilder.BuildingSpec Spec, uint[] Leaves, uint[] Panes);

    /// <summary>A house of a town. It is built anew on its own when its design changes.</summary>
    private sealed class House
    {
        public SettlementMeshBuilder.BuildingSpec Spec = null!;
        public readonly List<Entity> Children = new();
        public readonly List<StaticHandle> Statics = new();
    }

    private readonly Dictionary<(string Design, int Version), HouseModel> _houseModels = new();
    private readonly Dictionary<StreetPropKind, (uint MeshId, SettlementMeshBuilder.BuildingSpec Spec)> _propModels = new();
    private readonly HashSet<string> _changedDesigns = new(StringComparer.OrdinalIgnoreCase);
    private ulong _kitHash;
    private readonly Dictionary<(int Wcm, int Hcm, HouseTop Top), uint> _doorMeshCache = new();
    private readonly Dictionary<(int Wcm, int Hcm), uint> _glassMeshCache = new();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Settlements, (Entity e) => _scratch.Add(e));

        if (_kitHash == 0 || _changedDesigns.Count > 0) _kitHash = KitHash();

        foreach (var e in _scratch)
        {
            if (!e.IsAlive()) continue;
            var comp = e.Get<SettlementComponent>();
            ulong hash = ComputeHash(comp);
            bool groundReady = IsGroundReady(comp.On);
            if (_built.TryGetValue(e, out var prev) && prev.Hash == hash && prev.GroundReady == groundReady)
                continue;
            Rebuild(e, comp, hash, groundReady);
        }
        if (_changedDesigns.Count > 0) RebuildChangedHouses();

        if (_built.Count > _scratch.Count)
        {
            foreach (var e in _built.Keys.ToList())
                if (!e.IsAlive() || !e.Has<SettlementComponent>()) TearDown(e);
        }
    }

    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev)
    {
        foreach (var e in _built.Keys.ToList()) TearDown(e);
    }

    [Event]
    public void OnSettlementDeleted(ref EntityBeforeDeletedEvent ev)
    {
        if (_built.ContainsKey(ev.Entity)) TearDown(ev.Entity);
    }

    public bool TryGetPlan(Entity settlement, out SettlementPlanner.Plan plan)
    {
        if (_built.TryGetValue(settlement, out var b)) { plan = b.Plan; return true; }
        plan = null!;
        return false;
    }

    /// <summary>Ray-picks the closest auto-placed or anchored building lot inside <paramref name="settlement"/>.</summary>
    public bool TryPickLot(Entity settlement, in Vector3D<double> origin, Vector3 dir, float reach, out SettlementPlanner.BuildingLot found)
    {
        found = default;
        if (!_built.TryGetValue(settlement, out var b) || b.Plan.Buildings.Count == 0) return false;
        float best = reach;
        bool hitAny = false;
        foreach (var lot in b.Plan.Buildings)
        {
            var half = new Vector3(lot.Footprint.X * 0.5f, lot.Height * 0.5f, lot.Footprint.Y * 0.5f);
            var up = Vector3.Transform(Vector3.UnitY, lot.Rotation);
            var center = (lot.Position - origin).ToFloat() + up * (lot.Height * 0.5f);
            if (MapMath.RayBox(Vector3.Zero, dir, center, lot.Rotation, half, reach, out float d, out _) && d < best)
            {
                best = d;
                found = lot;
                hitAny = true;
            }
        }
        return hitAny;
    }

    /// <summary>The design of a building was edited, added or taken away: the houses of it are built anew, and the whole town if they take up other lots now.</summary>
    public void DesignChanged(string buildingId) => _changedDesigns.Add(buildingId);

    private void RebuildChangedHouses()
    {
        foreach (var key in _houseModels.Keys.Where(k => _changedDesigns.Contains(k.Design)).ToList())
        {
            _houseModels.Remove(key, out var model);
            foreach (uint id in model!.Leaves.Concat(model.Panes).Append(model.MeshId).Where(id => id != 0)) _meshes.UnloadMesh(id);
        }
        foreach (var (owner, state) in _built)
        {
            if (!owner.IsAlive()) continue;
            var comp = owner.Get<SettlementComponent>();
            for (int i = 0; i < state.Houses.Count; i++)
            {
                if (!_changedDesigns.Contains(state.Plan.Buildings[i].BuildingId)) continue;
                Clear(state.Houses[i].Children, state.Houses[i].Statics);
                state.Houses[i] = SpawnHouse(comp, state.Plan.Buildings[i], i);
            }
        }
        _changedDesigns.Clear();
    }

    /// <summary>Everything about the buildings that the plan of a town depends on.</summary>
    private ulong KitHash()
    {
        var h = new HashCode();
        foreach (var b in Proto.EnumeratePrototypes<SettlementBuildingPrototype>())
        {
            h.Add(b.ID); h.Add(b.TrimStyle); h.Add(b.Footprint); h.Add(b.Height); h.Add(b.MinDensity); h.Add(b.MaxDensity);
            h.Add(b.MaxSlopeDeg); h.Add(b.CornerPreferred); h.Add(b.Weight); h.Add(HouseDesigns.SideDoor(b.House));
            foreach (var style in b.Styles) h.Add(style);
        }
        return (uint)h.ToHashCode() | 1UL << 32;
    }

    private bool IsGroundReady(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return true;
        var planet = _bodies.PlanetOf(body);
        if (planet == Entity.Null) return false;
        return _ground.Soon(planet.Get<PlanetComponent>()) != null;
    }

    private void Rebuild(Entity owner, in SettlementComponent comp, ulong hash, bool groundReady)
    {
        TearDown(owner);
        var state = new BuiltSettlement { Hash = hash, GroundReady = groundReady };
        _built[owner] = state;

        if (comp.Nodes == null || comp.Nodes.Count == 0 || comp.Edges == null || comp.Edges.Count == 0)
            return;

        // Build surface context
        SettlementPlanner.SurfaceContext surface;
        if (!string.IsNullOrWhiteSpace(comp.On))
        {
            var planet = _bodies.PlanetOf(comp.On);
            if (planet == Entity.Null) return;
            var pComp = planet.Get<PlanetComponent>();
            var g = _ground.Soon(pComp);
            if (g == null) return; // wait until terrain finishes async generation
            var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());
            double sea = g.Climate.HasWater ? g.SeaLevelMeters : -1000.0;
            surface = new SettlementPlanner.SurfaceContext(g, frame, sea, IsPlanet: true);
        }
        else
        {
            surface = new SettlementPlanner.SurfaceContext(null, default, -1000.0, IsPlanet: false);
        }

        var kit = Proto.EnumeratePrototypes<SettlementBuildingPrototype>().ToList();
        var plan = SettlementPlanner.Build(comp, surface, kit);
        state.Plan = plan;

        // Grade planet terrain beneath every building, town square, intersection hub, and roadbed so buildings & plazas
        // cut cleanly into hillsides with smooth C2 cut-and-fill embankments (no floating stilts or dirt poking into floors!).
        if (surface.IsPlanet && surface.Ground != null)
        {
            int gradeOwnerId = (owner.Id & 0x0FFFFFFF) | 0x20000000;
            if (SettlementGrading.Grade(plan, comp.RoadClass != SettlementRoadClass.Dirt, surface.Ground, surface.Frame, gradeOwnerId))
            {
                state.GradedGround = surface.Ground;
                state.GradeOwnerId = gradeOwnerId;
            }
        }

        // Keep the settlement entity's Transform anchored at the settlement center so Map Editor focus/selection finds it!
        if (owner.Has<TransformComponent>() && plan.Anchor != default)
        {
            owner.Get<TransformComponent>().Position = plan.Anchor;
            if (!owner.Has<TransformDirtyComponent>()) AddComponent(owner, new TransformDirtyComponent());
        }

        var roadSurface = comp.RoadClass switch
        {
            SettlementRoadClass.Asphalt => RoadSurfaceKind.Asphalt,
            SettlementRoadClass.Cobble => RoadSurfaceKind.Cobble,
            _ => RoadSurfaceKind.Dirt
        };
        var roadMat = _materials.GetOrCreateTrimMaterial(TrimSheetKind.Road);
        var villageMat = _materials.GetOrCreateTrimMaterial(TrimSheetKind.ArchVillage);
        var townMat = _materials.GetOrCreateTrimMaterial(TrimSheetKind.ArchTown);
        var roadSlots = BuildRoadSlots(roadSurface);

        // Per-vertex ground snapping helper (in plan.Anchor local space) using the upper envelope of both continuous
        // HeightOf and the flat rendered LOD0 terrain triangles (Underfoot) so roads NEVER sink under mesh facets!
        Func<Vector3, Vector3>? snapAnchorLocal = null;
        if (surface.IsPlanet && surface.Ground != null)
        {
            var gSnap = surface.Ground;
            var fSnap = surface.Frame;
            var anchorPos = plan.Anchor;
            snapAnchorLocal = localPt =>
            {
                var worldPt = anchorPos + localPt.ToDouble();
                var pLocal = fSnap.In(worldPt);
                double len = pLocal.Length;
                if (len < 1e-6) return localPt;
                var dir = pLocal / len;
                float surfH = MathF.Max(gSnap.HeightOf(dir), gSnap.Underfoot(dir));
                var surfWorld = fSnap.Out(dir * (gSnap.Radius + surfH));
                return (surfWorld - anchorPos).ToFloat();
            };
        }

        // Suppress raised sidewalks on whichever side of a perimeter road faces into a Town Square (no curbs slicing plazas!)
        Func<Vector3, bool>? suppressSwAnchorLocal = plan.Squares.Count > 0
            ? localPt => SettlementPlanner.IsInsideAnyTownSquare(plan.Anchor + localPt.ToDouble(), plan.Squares)
            : null;

        // 1. Spawn conforming road ribbon meshes + exact walkable colliders (Normal+SPOM trim + Mega-Material Slots!)
        bool pavedRoadMesh = roadSurface is RoadSurfaceKind.Cobble or RoadSurfaceKind.Asphalt;
        foreach (var ribbon in plan.Roads)
        {
            if (ribbon.Stations.Count < 2) continue;
            var localStations = new List<SettlementMeshBuilder.RoadStation>(ribbon.Stations.Count);
            foreach (var st in ribbon.Stations)
                localStations.Add(new SettlementMeshBuilder.RoadStation((st.Position - plan.Anchor).ToFloat(), st.Up, st.Right, st.DistanceMeters));

            var (verts, inds) = SettlementMeshBuilder.BuildRoadRibbon(
                localStations, ribbon.Width, roadSurface, isAlley: false,
                startHubRadius: ribbon.StartHubRadius, endHubRadius: ribbon.EndHubRadius,
                pathSeed: ribbon.EdgeIndex + comp.Seed, snapToGround: snapAnchorLocal,
                suppressSidewalkAt: suppressSwAnchorLocal);
            if (verts.Length == 0) continue;

            uint meshId = _meshes.UploadDynamicMesh(verts, inds);
            _meshes.GetMesh(meshId)?.AddRef();
            state.DynamicMeshes.Add(meshId);
            state.Children.Add(SpawnRenderChild(plan.Anchor, Quaternion.Identity, meshId, roadMat, roadSlots));

            // Paved roads get millimeter-exact Bepu triangle-mesh colliders matching every curb, sidewalk & hillside crown;
            // flush ground-hugging dirt/mud roads ride directly on GroundColliderSystem's exact graded terrain collider!
            if (pavedRoadMesh)
            {
                var colPos = new Vector3[verts.Length];
                for (int vi = 0; vi < verts.Length; vi++) colPos[vi] = verts[vi].Position;
                var h = _bepu.AddStaticMesh(plan.Anchor, Quaternion.Identity, colPos, inds);
                if (h.Value >= 0) state.Statics.Add(h);
            }
        }

        // 2. Spawn circular intersection hubs (ground-conforming + exact mesh collider for paved crossroads!)
        foreach (var hub in plan.Hubs)
        {
            Func<Vector3, float>? hubGroundY = null;
            if (surface.IsPlanet && surface.Ground != null)
            {
                var gSnap = surface.Ground;
                var fSnap = surface.Frame;
                var hPos = hub.Position;
                var hRot = hub.Rotation;
                var invHRot = Quaternion.Conjugate(hRot);
                hubGroundY = localPt =>
                {
                    var wPt = hPos + Vector3.Transform(localPt, hRot).ToDouble();
                    var pLocal = fSnap.In(wPt);
                    double len = pLocal.Length;
                    if (len < 1e-6) return 0f;
                    var dir = pLocal / len;
                    float surfH = MathF.Max(gSnap.HeightOf(dir), gSnap.Underfoot(dir));
                    var surfWorld = fSnap.Out(dir * (gSnap.Radius + surfH));
                    return Vector3.Transform((surfWorld - hPos).ToFloat(), invHRot).Y;
                };
            }
            var (verts, inds) = SettlementMeshBuilder.BuildIntersectionHub(hub.Radius, roadSurface, hubGroundY);
            if (verts.Length == 0) continue;
            uint meshId = _meshes.UploadDynamicMesh(verts, inds);
            _meshes.GetMesh(meshId)?.AddRef();
            state.DynamicMeshes.Add(meshId);
            state.Children.Add(SpawnRenderChild(hub.Position, hub.Rotation, meshId, roadMat, roadSlots));
            if (pavedRoadMesh)
            {
                var colPos = new Vector3[verts.Length];
                for (int vi = 0; vi < verts.Length; vi++) colPos[vi] = verts[vi].Position;
                var h = _bepu.AddStaticMesh(hub.Position, hub.Rotation, colPos, inds);
                if (h.Value >= 0) state.Statics.Add(h);
            }
        }

        // 2b. Spawn paved Town Squares (Marktplatz) detected from closed road loops (exact mesh collider!)
        var squareSurface = comp.RoadClass == SettlementRoadClass.Dirt ? RoadSurfaceKind.Cobble : roadSurface;
        var squareSlots = BuildRoadSlots(squareSurface);
        foreach (var sq in plan.Squares)
        {
            var innerLocal = sq.RingInner.Select(p => (p - sq.Center).ToFloat()).ToList();
            var outerLocal = sq.RingOuter.Select(p => (p - sq.Center).ToFloat()).ToList();
            Func<Vector3, Vector3>? sqSnap = null;
            if (surface.IsPlanet && surface.Ground != null)
            {
                var gSnap = surface.Ground;
                var fSnap = surface.Frame;
                var sqCenter = sq.Center;
                sqSnap = localPt =>
                {
                    var wPt = sqCenter + localPt.ToDouble();
                    var pLocal = fSnap.In(wPt);
                    double len = pLocal.Length;
                    if (len < 1e-6) return localPt;
                    var dir = pLocal / len;
                    float surfH = MathF.Max(gSnap.HeightOf(dir), gSnap.Underfoot(dir));
                    var surfWorld = fSnap.Out(dir * (gSnap.Radius + surfH));
                    return (surfWorld - sqCenter).ToFloat();
                };
            }
            var (verts, inds) = SettlementMeshBuilder.BuildTownSquare(Vector3.Zero, sq.Up, innerLocal, outerLocal, squareSurface, sqSnap);
            if (verts.Length == 0) continue;
            uint meshId = _meshes.UploadDynamicMesh(verts, inds);
            _meshes.GetMesh(meshId)?.AddRef();
            state.DynamicMeshes.Add(meshId);
            state.Children.Add(SpawnRenderChild(sq.Center, Quaternion.Identity, meshId, roadMat, squareSlots));
            var colPos = new Vector3[verts.Length];
            for (int vi = 0; vi < verts.Length; vi++) colPos[vi] = verts[vi].Position;
            var sqH = _bepu.AddStaticMesh(sq.Center, Quaternion.Identity, colPos, inds);
            if (sqH.Value >= 0) state.Statics.Add(sqH);
        }

        // 2c. Spawn walkable alleyways (Gassen: uneven cobbles or trodden muddy dirt) conforming tightly to graded terrain!
        var cobbleAlleySlots = BuildRoadSlots(RoadSurfaceKind.Cobble);
        var mudAlleySlots = BuildRoadSlots(RoadSurfaceKind.Mud);
        int alleyIdx = 0;
        foreach (var alley in plan.Alleyways)
        {
            if (alley.Stations.Count < 2) continue;
            var localStations = alley.Stations
                .Select(st => new SettlementMeshBuilder.RoadStation((st.Position - plan.Anchor).ToFloat(), st.Up, st.Right, st.DistanceMeters))
                .ToList();
            var surf = alley.IsMud ? RoadSurfaceKind.Mud : RoadSurfaceKind.Cobble;
            var (verts, inds) = SettlementMeshBuilder.BuildRoadRibbon(
                localStations, alley.Width, surf, isAlley: true, pathSeed: alleyIdx * 17 + comp.Seed, snapToGround: snapAnchorLocal);
            alleyIdx++;
            if (verts.Length == 0) continue;
            uint meshId = _meshes.UploadDynamicMesh(verts, inds);
            _meshes.GetMesh(meshId)?.AddRef();
            state.DynamicMeshes.Add(meshId);
            state.Children.Add(SpawnRenderChild(plan.Anchor, Quaternion.Identity, meshId, roadMat, alley.IsMud ? mudAlleySlots : cobbleAlleySlots));
        }

        // 3. Spawn hollow enterable modular buildings, compound wall colliders, real hinged doors, and breakable refractive glass windows!
        int doorCount = 0, glassCount = 0;
        for (int i = 0; i < plan.Buildings.Count; i++)
        {
            var house = SpawnHouse(comp, plan.Buildings[i], i);
            state.Houses.Add(house);
            doorCount += house.Spec.Doors.Length;
            glassCount += house.Spec.Windows.Length;
        }

        // 4. Spawn street-dressing props (lamps, market stalls, wells)
        var propSlots = BuildArchSlots(comp.Seed ^ 0x55AA);
        foreach (var prop in plan.Props)
        {
            if (!Enum.TryParse<StreetPropKind>(prop.Archetype, ignoreCase: true, out var arch))
                continue;
            var (meshId, spec) = GetOrBuildProp(arch);
            var mat = string.Equals(prop.TrimStyle, "ArchTown", StringComparison.OrdinalIgnoreCase) ? townMat : villageMat;
            var ent = SpawnRenderChild(prop.Position, prop.Rotation, meshId, mat, propSlots);
            state.Children.Add(ent);
            if (arch == StreetPropKind.StreetLamp) state.Children.Add(SpawnLampLight(prop));
            foreach (var box in spec.Colliders)
            {
                var colWorld = prop.Position + Vector3.Transform(box.Center, prop.Rotation).ToDouble();
                var handle = _bepu.AddStaticBox(colWorld, prop.Rotation, box.Size);
                _bepu.SetStaticOwner(handle, ent);
                state.Statics.Add(handle);
            }
        }

        // 5. Two-tier foliage masking (category-based so all future Plant Editor species are handled automatically!):
        //    - Tier A (Trees/Rocks + tighter Shrubs ONLY; leaves biome grass 100% untouched around and between every house!):
        //      wide clearings + continuous road corridors with a gradual ~9-10 m woodland cutback so tall trees & boulders
        //      stay well clear of roofs/roads and taper naturally into shorter edge saplings & roadside shrubs!
        //    - Tier B (Exact tight footprint masks for ALL foliage including MeadowGrass): exact oriented boxes/cylinders hugging
        //      building walls, road curbs, town squares, and mud/cobble alleyways so ZERO trees/shrubs/grass ever clip inside!
        static List<string> TreeRockExclusions() => new() { "@Tree", "@Rock" };
        static List<string> ShrubExclusions() => new() { "@Shrub" };

        void EmitZone(in Vector3D<double> pos, Quaternion rot, FoliageZoneShape shape, float radius, Vector3 halfExtents, float falloff, int priority, float densityMult, List<string>? excludeSpecies)
        {
            var fz = SpawnEntity();
            AddComponent(fz, new TransformComponent { Position = pos, Rotation = rot, Scale = Vector3.One });
            AddComponent(fz, new TransformDirtyComponent());
            AddComponent(fz, new FoliageZoneComponent
            {
                Shape = shape,
                Radius = radius,
                HalfExtents = halfExtents,
                Falloff = falloff,
                Priority = priority,
                DensityMultiplier = densityMult,
                ScaleMultiplier = 1f,
                ExcludeSpecies = excludeSpecies
            });
            _maps.Adopt(fz, owner);
            state.Children.Add(fz);
        }

        // Tier A: Largest clearings first so huge building/plaza pads are never dropped by smaller nearby alley pads!
        var sortedClearings = new List<SettlementPlanner.ClearingPad>(plan.Clearings);
        sortedClearings.Sort((a, b) => b.Radius.CompareTo(a.Radius));
        var emittedTreeClearings = new List<SettlementPlanner.ClearingPad>(sortedClearings.Count);
        foreach (var pad in sortedClearings)
        {
            bool covered = false;
            for (int k = 0; k < emittedTreeClearings.Count; k++)
            {
                var ex = emittedTreeClearings[k];
                double dist = (pad.Position - ex.Position).Length;
                if (dist + pad.Radius <= ex.Radius + 1.2) { covered = true; break; }
            }
            if (covered) continue;
            emittedTreeClearings.Add(pad);
            // Wide gradual tree/boulder cutback (10 m taper) + tighter shrub verge (3.5 m taper) — grass untouched!
            float treeR = pad.Radius + 1.2f;
            EmitZone(pad.Position, Quaternion.Identity, FoliageZoneShape.Sphere, treeR, new Vector3(treeR), falloff: 10.0f, priority: 10, densityMult: 1f, excludeSpecies: TreeRockExclusions());
            float shrubR = MathF.Max(1.8f, pad.Radius - 1.2f);
            EmitZone(pad.Position, Quaternion.Identity, FoliageZoneShape.Sphere, shrubR, new Vector3(shrubR), falloff: 3.5f, priority: 10, densityMult: 1f, excludeSpecies: ShrubExclusions());
        }

        // Tier B1: Exact oriented boxes for every building footprint + foundation plinth (+0.42 m) + front doorstep (+0.95 m)
        // so ZERO grass blades can ever poke out of stone foundations, doorsteps, or walls!
        int tightMaskCount = 0;
        foreach (var lot in plan.Buildings)
        {
            var fwd = Vector3.Transform(Vector3.UnitZ, lot.Rotation);
            var maskPos = lot.Position + (fwd * 0.26f).ToDouble();
            var half = new Vector3(MathF.Max(1.6f, lot.Footprint.X * 0.5f) + 0.44f, 14f, MathF.Max(1.6f, lot.Footprint.Y * 0.5f) + 0.72f);
            EmitZone(maskPos, lot.Rotation, FoliageZoneShape.Box, half.Length(), half, falloff: 0.45f, priority: 20, densityMult: 0f, excludeSpecies: null);
            tightMaskCount++;
        }
        // Clear grass immediately inside stone wells & market stalls so blades don't stab through masonry bases
        foreach (var prop in plan.Props)
        {
            float pr = string.Equals(prop.Archetype, "StreetLamp", StringComparison.OrdinalIgnoreCase) ? 0.55f : 1.75f;
            EmitZone(prop.Position, prop.Rotation, FoliageZoneShape.Cylinder, pr, new Vector3(pr, 8f, pr), falloff: 0.35f, priority: 20, densityMult: 0f, excludeSpecies: null);
            tightMaskCount++;
        }

        // Helper for exact oriented road & alleyway ribbon segments: merges consecutive near-collinear stations into
        // compact ~10-12 m OBBs (cutting 350+ tiny boxes down to ~60-80 while staying blade-perfect along curved roads!)
        void EmitRibbonMasks(IReadOnlyList<SettlementPlanner.RoadPoint> stations, float halfWidth, float falloff = 0.28f, int priority = 20, float densityMult = 0f, List<string>? excludeSpecies = null)
        {
            int i = 0;
            while (i < stations.Count - 1)
            {
                int j = i + 1;
                var startPt = stations[i].Position;
                var startUp = stations[i].Up;
                while (j + 1 < stations.Count)
                {
                    var candEnd = stations[j + 1].Position;
                    float span = (float)(candEnd - startPt).Length;
                    if (span > 11.5f) break;
                    var chord = (candEnd - startPt).ToFloat();
                    chord -= startUp * Vector3.Dot(chord, startUp);
                    float cLen = chord.Length();
                    if (cLen < 0.25f) { j++; continue; }
                    var cDir = chord / cLen;
                    bool straight = true;
                    for (int k = i + 1; k <= j; k++)
                    {
                        var rel = (stations[k].Position - startPt).ToFloat();
                        rel -= startUp * Vector3.Dot(rel, startUp);
                        float along = Vector3.Dot(rel, cDir);
                        float lat = (rel - cDir * along).Length();
                        if (lat > 0.22f) { straight = false; break; }
                    }
                    if (!straight) break;
                    j++;
                }

                var a = stations[i];
                var b = stations[j];
                var mid = (a.Position + b.Position) * 0.5;
                var seg = (b.Position - a.Position).ToFloat();
                float len = seg.Length();
                if (len >= 0.25f)
                {
                    var up = Vector3.Normalize(a.Up + b.Up);
                    var fwd = seg / len;
                    var right = Vector3.Normalize(Vector3.Cross(up, fwd));
                    fwd = Vector3.Normalize(Vector3.Cross(right, up));
                    var rot = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                        right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, fwd.X, fwd.Y, fwd.Z, 0, 0, 0, 0, 1)));
                    var half = new Vector3(halfWidth, 10f, len * 0.5f + 0.35f);
                    EmitZone(mid, rot, FoliageZoneShape.Box, half.Length(), half, falloff, priority, densityMult, excludeSpecies);
                    tightMaskCount++;
                }
                i = j;
            }
        }

        // Tier B2: Exact main road + sidewalk curb footprints (grass grows right up to the outer sidewalk/road edge!)
        // PLUS continuous Tier A roadside woodland cutback corridors (zero pinched gaps along winding roads, smooth 9.5 m taper!)
        bool pavedRoad = roadSurface is RoadSurfaceKind.Cobble or RoadSurfaceKind.Asphalt;
        foreach (var ribbon in plan.Roads)
        {
            float halfW = ribbon.Width * 0.5f + (pavedRoad ? 1.42f : 0.25f);
            EmitRibbonMasks(ribbon.Stations, halfW);
            EmitRibbonMasks(ribbon.Stations, halfW + 1.8f, falloff: 9.5f, priority: 10, densityMult: 1f, excludeSpecies: TreeRockExclusions());
        }

        // Tier B3: Exact mud & cobble alleyway footprints (grass grows right up onto pushed-aside mud berms while keeping trough clear!)
        foreach (var alley in plan.Alleyways)
            EmitRibbonMasks(alley.Stations, alley.IsMud ? (alley.Width * 0.44f) : (alley.Width * 0.5f + 0.08f));

        // Tier B4: Exact intersection hubs & Town Squares (Marktplatz)
        foreach (var hub in plan.Hubs)
        {
            EmitZone(hub.Position, hub.Rotation, FoliageZoneShape.Cylinder, hub.Radius + 0.20f, new Vector3(hub.Radius, 10f, hub.Radius), falloff: 0.28f, priority: 20, densityMult: 0f, excludeSpecies: null);
            tightMaskCount++;
        }
        foreach (var sq in plan.Squares)
        {
            var sqRot = QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, sq.Up);
            // Cover interior plaza polygon tightly using wedge boxes from center to each perimeter edge (zero spillover outside ring!)
            for (int i = 0; i < sq.RingOuter.Count; i++)
            {
                var p0 = sq.RingOuter[i];
                var p1 = sq.RingOuter[(i + 1) % sq.RingOuter.Count];
                var edgeMid = (p0 + p1) * 0.5;
                var radial = (edgeMid - sq.Center).ToFloat();
                radial -= sq.Up * Vector3.Dot(radial, sq.Up);
                float rLen = radial.Length();
                float edgeLen = (float)(p1 - p0).Length;
                if (rLen < 0.5f) continue;
                var fwd = radial / rLen;
                var right = Vector3.Normalize(Vector3.Cross(sq.Up, fwd));
                fwd = Vector3.Normalize(Vector3.Cross(right, sq.Up));
                var rot = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                    right.X, right.Y, right.Z, 0, sq.Up.X, sq.Up.Y, sq.Up.Z, 0, fwd.X, fwd.Y, fwd.Z, 0, 0, 0, 0, 1)));
                var boxCenter = sq.Center + (fwd * (rLen * 0.5f)).ToDouble();
                var half = new Vector3(MathF.Max(1.0f, edgeLen * 0.36f), 10f, rLen * 0.52f);
                EmitZone(boxCenter, rot, FoliageZoneShape.Box, half.Length(), half, falloff: 0.28f, priority: 20, densityMult: 0f, excludeSpecies: null);
                tightMaskCount++;
            }
            // Central disc fills the hub of the radial wedges cleanly
            float coreR = MathF.Max(2.5f, sq.Radius * 0.45f);
            EmitZone(sq.Center, sqRot, FoliageZoneShape.Cylinder, coreR, new Vector3(coreR, 10f, coreR), falloff: 0.28f, priority: 20, densityMult: 0f, excludeSpecies: null);
            tightMaskCount++;
        }

        LogInfo($"Built settlement ({comp.Style}, {comp.RoadClass}): {plan.Roads.Count} roads, {plan.Squares.Count} town squares, {plan.Alleyways.Count} alleyways, {plan.Buildings.Count} enterable buildings ({doorCount} doors, {glassCount} glass panes), {plan.Props.Count} props, {emittedTreeClearings.Count} tree clearings, {tightMaskCount} exact grass masks.");
    }

    /// <summary>The light of a street lamp, just under its lantern.</summary>
    private Entity SpawnLampLight(in SettlementPlanner.PropPlacement lamp)
    {
        var light = SpawnEntity();
        AddComponent(light, new TransformComponent { Position = lamp.Position + Vector3.Transform(new Vector3(0f, 3.4f, 0.88f), lamp.Rotation).ToDouble(), Rotation = lamp.Rotation, Scale = Vector3.One });
        AddComponent(light, new TransformDirtyComponent());
        AddComponent(light, new LightComponent { LightType = LightType.Point, Color = new Vector3(1f, 0.74f, 0.42f), Intensity = 2.5f, Range = 11f, Unseen = true });
        _maps.Adopt(light);
        return light;
    }

    private Entity SpawnRenderChild(in Vector3D<double> pos, Quaternion rot, uint meshId, Silk.NET.Vulkan.DescriptorSet matSet, List<MaterialSlot> slots)
    {
        var e = SpawnEntity();
        AddComponent(e, new TransformComponent { Position = pos, Rotation = rot, Scale = Vector3.One });
        AddComponent(e, new TransformDirtyComponent());
        AddComponent(e, new RenderMeshComponent { MeshId = meshId });
        AddComponent(e, new MaterialComponent { DescriptorSet = matSet, Slots = slots });
        _maps.Adopt(e);
        return e;
    }

    /// <summary>
    /// Builds 7-slot G-Buffer mega-material parameters for one storybook Old-World building (zero albedo textures needed!).
    /// Slot 0: Stucco/Plaster wall | 1: Dark Walnut Timber | 2: Scalloped Terracotta Roof | 3: Honey-Sandstone Masonry
    /// | 4: Forged Wrought Iron (Metal) | 5: Golden-Amber Oak Doors/Floors | 6: Cozy Candlelit Interior Plaster.
    /// </summary>
    private static List<MaterialSlot> BuildArchSlots(int variantHash, string walls = "", string tiles = "")
    {
        uint h = unchecked((uint)variantHash * 2654435761u);
        int pal = (int)(h % 6u);
        float grime = 0.08f + ((h >> 8) & 15u) / 15f * 0.16f;

        var (wallA, wallB, wallC) = HousePalette.Of(HousePalette.Walls, walls, pal);
        var (roofA, roofB, roofC) = HousePalette.Of(HousePalette.Tiles, tiles, pal & 1);

        return new List<MaterialSlot>(7)
        {
            // 0: Exterior Adobe / Lime Stucco Plaster (genuine chalky Kalkputz, never plywood streaks!)
            new(SurfaceMaterial.Plaster, wallA, wallB, wallC, dirty: grime, damage: 0.12f, dirt: 0.04f),
            // 1: Dark Walnut Structural Timber (alternating gnarled wood grain on corbels, frames, corner posts & beams!)
            new(SurfaceMaterial.Wood, new Vector3(0.055f, 0.024f, 0.010f), new Vector3(0.115f, 0.052f, 0.022f), new Vector3(0.028f, 0.014f, 0.006f), dirty: grime * 0.7f, damage: 0.14f),
            // 2: Scalloped Fired-Clay Barrel Roof Tiles (Stone mineral matte)
            new(SurfaceMaterial.Stone, roofA, roofB, roofC, dirty: grime + 0.06f, damage: 0.10f),
            // 3: Fractured Fieldstone & Granite Foundation Plinth, Sills & Stepped Chimneys (dark basalt / warm grey / ochre stone!)
            new(SurfaceMaterial.Stone, new Vector3(0.075f, 0.074f, 0.072f), new Vector3(0.24f, 0.21f, 0.17f), new Vector3(0.26f, 0.17f, 0.095f), dirty: grime + 0.10f, damage: 0.14f, dirt: 0.08f),
            // 4: Forged Black Wrought Iron (real PBR Metal: sign brackets, hinges, mullions, lantern arms, finials!)
            new(SurfaceMaterial.Metal, new Vector3(0.05f, 0.055f, 0.065f), new Vector3(0.11f, 0.12f, 0.13f), new Vector3(0.16f, 0.07f, 0.03f), dirty: 0.22f, damage: 0.15f),
            // 5: Warm Honey-Oak Alternating Planks (gnarled arched doors, interior floors, stairs, shop signboards)
            new(SurfaceMaterial.Wood, new Vector3(0.32f, 0.11f, 0.028f), new Vector3(0.50f, 0.20f, 0.050f), new Vector3(0.16f, 0.055f, 0.015f), dirty: grime * 0.5f, damage: 0.10f),
            // 6: Cozy Candlelit Interior Adobe Lime Plaster (warm cream when seen through glass or walking inside!)
            new(SurfaceMaterial.Plaster, new Vector3(0.56f, 0.46f, 0.32f), new Vector3(0.72f, 0.62f, 0.46f), new Vector3(0.28f, 0.20f, 0.12f), dirty: 0.05f)
        };
    }

    /// <summary>Builds 3-slot G-Buffer mega-material parameters for roads, plazas & muddy alleys in linear RGB (0: Deck, 1: Curb, 2: Sidewalk Flagstones).</summary>
    private static List<MaterialSlot> BuildRoadSlots(RoadSurfaceKind surface)
    {
        var deck = surface switch
        {
            RoadSurfaceKind.Asphalt => new MaterialSlot(SurfaceMaterial.Stone, new Vector3(0.042f, 0.045f, 0.052f), new Vector3(0.075f, 0.080f, 0.088f), new Vector3(0.028f, 0.030f, 0.034f), dirty: 0.26f, damage: 0.18f),
            // High-contrast European cobblestones matching Reference Photos 1-4: dark charcoal basalt (A), weathered mid-grey granite (B), warm iron-oxide ochre/sandstone (C)!
            RoadSurfaceKind.Cobble  => new MaterialSlot(SurfaceMaterial.Stone, new Vector3(0.030f, 0.033f, 0.040f), new Vector3(0.125f, 0.128f, 0.130f), new Vector3(0.175f, 0.118f, 0.068f), dirty: 0.14f, damage: 0.12f, dirt: 0.05f),
            // Deeply churned wet mud + standing puddles (Reference Photos 3 & 4: grey-brown clod crests A, rich dark brown mud B, saturated wet mud C!)
            RoadSurfaceKind.Mud     => new MaterialSlot(SurfaceMaterial.Mud,   new Vector3(0.105f, 0.082f, 0.058f), new Vector3(0.062f, 0.042f, 0.024f), new Vector3(0.030f, 0.022f, 0.014f), dirty: 0.24f, dirt: 0.16f),
            // Dry packed country dirt & gravel footpath (Reference Photos 1 & 2: sunlit dusty clay track A, earthy trail brown B, embedded pale gravel pebbles C!)
            _                       => new MaterialSlot(SurfaceMaterial.Mud,   new Vector3(0.255f, 0.155f, 0.080f), new Vector3(0.140f, 0.092f, 0.050f), new Vector3(0.235f, 0.210f, 0.172f), dirty: 0.16f, dirt: 0.12f)
        };
        var curb = new MaterialSlot(SurfaceMaterial.Stone, new Vector3(0.065f, 0.066f, 0.070f), new Vector3(0.175f, 0.168f, 0.152f), new Vector3(0.170f, 0.115f, 0.068f), dirty: 0.18f, damage: 0.12f);
        var sidewalk = new MaterialSlot(SurfaceMaterial.Stone, new Vector3(0.068f, 0.068f, 0.070f), new Vector3(0.185f, 0.172f, 0.150f), new Vector3(0.175f, 0.118f, 0.068f), dirty: 0.14f, damage: 0.10f);
        return new List<MaterialSlot>(3) { deck, curb, sidewalk };
    }

    private Entity SpawnGlassChild(in Vector3D<double> pos, Quaternion rot, Vector3 scale, uint meshId, List<MaterialSlot> slots)
    {
        var e = SpawnEntity();
        AddComponent(e, new TransformComponent { Position = pos, Rotation = rot, Scale = scale });
        AddComponent(e, new TransformDirtyComponent());
        AddComponent(e, new RenderMeshComponent { MeshId = meshId });
        AddComponent(e, new MaterialComponent { Slots = slots });
        _maps.Adopt(e);
        return e;
    }

    private static readonly List<MaterialSlot> GlassSlots =
    [
        // Cool blue-tinted Old-World leaded glass matching the reference painting (drawn by ray-traced GlassPass!)
        new(SurfaceMaterial.Glass, new Vector3(0.68f, 0.85f, 0.90f), Vector3.One, Vector3.One, dirty: 0.06f) { Ior = 1.03f }
    ];

    /// <summary>A hollow house that can be walked into: its mesh and collision, hinged doors, and glass that breaks.</summary>
    private House SpawnHouse(in SettlementComponent comp, in SettlementPlanner.BuildingLot lot, int lotIdx)
    {
        var design = Proto.TryIndex<SettlementBuildingPrototype>(lot.BuildingId)?.House ?? new HouseDesign();
        int lotHash = SettlementPlanner.StableHash(lot.LotKey);
        var model = ModelOf(lot.BuildingId, design, lotHash);
        var spec = model.Spec;
        var made = new House { Spec = spec };
        var mat = _materials.GetOrCreateTrimMaterial(string.Equals(lot.TrimStyle, "ArchTown", StringComparison.OrdinalIgnoreCase) ? TrimSheetKind.ArchTown : TrimSheetKind.ArchVillage);
        // Per-instance G-Buffer mega-material palette (sunlit ochre, apricot, cream, terracotta, honey-gold) — zero albedo VRAM!
        int colours = comp.Seed + lotIdx * 131 + lotHash;
        var slots = BuildArchSlots(colours, design.Walls, design.Tiles);
        var ent = SpawnRenderChild(lot.Position, lot.Rotation, model.MeshId, mat, spec.Slots == slots.Count ? slots : SlotsOfAll(colours, HouseDesigns.Fitted(design), slots));
        made.Children.Add(ent);

        // Compound wall/floor/roof colliders: never blocks doorways or cutout windows!
        foreach (var box in spec.Colliders)
        {
            var colWorld = lot.Position + Vector3.Transform(box.Center, lot.Rotation).ToDouble();
            var handle = _bepu.AddStaticBox(colWorld, Turned(lot.Rotation, box.Yaw), box.Size);
            _bepu.SetStaticOwner(handle, ent);
            made.Statics.Add(handle);
        }
        // Roofs, dormers, turrets and crooked walls, which no box fits.
        if (spec.SolidIndices.Length > 0)
        {
            var solid = _bepu.AddStaticMesh(lot.Position, lot.Rotation, spec.SolidVertices, spec.SolidIndices);
            _bepu.SetStaticOwner(solid, ent);
            made.Statics.Add(solid);
        }

        // Real hinged wooden doors mounted on their left jamb!
        for (int i = 0; i < spec.Doors.Length; i++)
        {
            var door = spec.Doors[i];
            var hingeWorld = lot.Position + Vector3.Transform(door.HingeLocal, lot.Rotation).ToDouble();
            var doorRot = Turned(lot.Rotation, door.YawDeg * (MathF.PI / 180f));
            uint doorMeshId = model.Leaves[i] != 0 ? model.Leaves[i] : GetOrBuildDoorMesh(door.Width, door.Height, 0.09f, door.Top);
            var doorEnt = SpawnRenderChild(hingeWorld, doorRot, doorMeshId, mat, slots);
            var leafCenter = hingeWorld + Vector3.Transform(new Vector3(door.Width * 0.5f, door.Height * 0.5f, 0f), doorRot).ToDouble();
            var dHandle = _bepu.AddStaticBox(leafCenter, doorRot, new Vector3(MathF.Max(0.4f, door.Width - 0.04f), MathF.Max(1.0f, door.Height - 0.02f), 0.09f));
            _bepu.SetStaticOwner(dHandle, doorEnt);
            AddComponent(doorEnt, new SettlementDoorComponent
            {
                HingePosition = hingeWorld,
                BaseRotation = doorRot,
                Width = door.Width,
                Height = door.Height,
                Thickness = 0.09f,
                StaticHandleValue = dHandle.Value
            });
            made.Children.Add(doorEnt);
        }

        // Real breakable refractive glass panes rendered by GlassPass (square ones share one unit mesh scaled per window -> 1 instanced draw call!)
        for (int i = 0; i < spec.Windows.Length; i++)
        {
            var win = spec.Windows[i];
            var winWorld = lot.Position + Vector3.Transform(win.CenterLocal, lot.Rotation).ToDouble();
            var winRot = Turned(lot.Rotation, win.YawDeg * (MathF.PI / 180f));
            var winEnt = model.Panes[i] != 0
                ? SpawnGlassChild(winWorld, winRot, Vector3.One, model.Panes[i], GlassSlots)
                : SpawnGlassChild(winWorld, winRot, new Vector3(win.Width, win.Height, 0.04f), GetOrBuildUnitGlassMesh(), GlassSlots);
            var wHandle = _bepu.AddStaticBox(winWorld, winRot, new Vector3(win.Width, win.Height, 0.08f));
            _bepu.SetStaticOwner(wHandle, winEnt);
            AddComponent(winEnt, new BreakableWindowComponent
            {
                Center = winWorld,
                Rotation = winRot,
                Width = win.Width,
                Height = win.Height,
                Thickness = 0.04f,
                Health = 16f,
                StaticHandleValue = wHandle.Value
            });
            made.Children.Add(winEnt);
        }
        return made;
    }

    private static readonly MaterialSlot BareBrick = new(SurfaceMaterial.Stone, new Vector3(0.34f, 0.075f, 0.030f), new Vector3(0.50f, 0.150f, 0.060f), new Vector3(0.20f, 0.045f, 0.022f), dirty: 0.16f, damage: 0.16f, dirt: 0.05f);

    /// <summary>The materials of a building with bare bricks or wings: those of each house in it, one after the other. A wing that doesn't say has the colours of the main house.</summary>
    private static List<MaterialSlot> SlotsOfAll(int colours, HouseDesign fitted, List<MaterialSlot> main)
    {
        var all = new List<MaterialSlot>(main) { BareBrick };
        foreach (var wing in fitted.Wings)
        {
            string Or(string own, string other) => own.Length > 0 ? own : other;
            all.AddRange(BuildArchSlots(colours, Or(wing.House.Walls, fitted.Walls), Or(wing.House.Tiles, fitted.Tiles)));
            all.Add(BareBrick);
        }
        return all;
    }

    private static Quaternion Turned(Quaternion rotation, float yaw) => Quaternion.Normalize(rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));

    private HouseModel ModelOf(string id, HouseDesign design, int lotHash)
    {
        int version = VersionOf(design, lotHash);
        if (_houseModels.TryGetValue((id, version), out var known) && _meshes.GetMesh(known.MeshId) != null) return known;
        var spec = SettlementMeshBuilder.BuildHouse(design, version);
        uint Upload(SettlementMeshBuilder.Shape? shape) => shape == null ? 0 : Kept(shape.Vertices, shape.Indices);
        return _houseModels[(id, version)] = new HouseModel(Kept(spec.Vertices, spec.Indices), spec,
            spec.Doors.Select(d => Upload(d.Leaf)).ToArray(), spec.Windows.Select(w => Upload(w.Pane)).ToArray());
    }

    /// <summary>What the house on a lot is made of.</summary>
    public SettlementMeshBuilder.BuildingSpec SpecOf(in SettlementPlanner.BuildingLot lot) =>
        ModelOf(lot.BuildingId, Proto.TryIndex<SettlementBuildingPrototype>(lot.BuildingId)?.House ?? new HouseDesign(), SettlementPlanner.StableHash(lot.LotKey)).Spec;

    /// <summary>In which of its versions a design stands on a lot.</summary>
    public static int VersionOf(HouseDesign design, int lotHash) => design.Shape.Straight ? 0 : (lotHash & int.MaxValue) % Math.Clamp(design.Shape.Versions, 1, HouseDesigns.MostVersions);

    private uint Kept(Vertex[] vertices, uint[] indices)
    {
        uint id = _meshes.UploadDynamicMesh(vertices, indices);
        _meshes.GetMesh(id)?.AddRef();
        return id;
    }

    private (uint MeshId, SettlementMeshBuilder.BuildingSpec Spec) GetOrBuildProp(StreetPropKind kind)
    {
        if (_propModels.TryGetValue(kind, out var cached) && _meshes.GetMesh(cached.MeshId) != null)
            return cached;
        var spec = SettlementMeshBuilder.BuildStreetProp(kind);
        return _propModels[kind] = (Kept(spec.Vertices, spec.Indices), spec);
    }

    private uint GetOrBuildDoorMesh(float width, float height, float thickness, HouseTop top)
    {
        var key = ((int)MathF.Round(width * 100f), (int)MathF.Round(height * 100f), top);
        if (_doorMeshCache.TryGetValue(key, out uint existing) && _meshes.GetMesh(existing) != null)
            return existing;
        var (verts, inds) = SettlementMeshBuilder.BuildDoorMesh(width, height, thickness, top);
        uint id = _meshes.UploadDynamicMesh(verts, inds);
        _meshes.GetMesh(id)?.AddRef();
        return _doorMeshCache[key] = id;
    }

    private uint GetOrBuildUnitGlassMesh()
    {
        var key = (100, 100);
        if (_glassMeshCache.TryGetValue(key, out uint existing) && _meshes.GetMesh(existing) != null)
            return existing;
        var (verts, inds) = SettlementMeshBuilder.BuildGlassPaneMesh(1f, 1f, 1f);
        uint id = _meshes.UploadDynamicMesh(verts, inds);
        _meshes.GetMesh(id)?.AddRef();
        return _glassMeshCache[key] = id;
    }

    private void TearDown(Entity owner)
    {
        if (!_built.Remove(owner, out var b)) return;
        b.GradedGround?.ClearGradePads(b.GradeOwnerId);
        foreach (var house in b.Houses) Clear(house.Children, house.Statics);
        Clear(b.Children, b.Statics);
        foreach (var id in b.DynamicMeshes) _meshes.UnloadMesh(id);
    }

    private void Clear(List<Entity> children, List<StaticHandle> statics)
    {
        foreach (var h in statics) _bepu.RemoveStatic(h);
        foreach (var c in children)
        {
            if (!c.IsAlive()) continue;
            if (c.Has<SettlementDoorComponent>() && c.Get<SettlementDoorComponent>().StaticHandleValue >= 0)
                _bepu.RemoveStatic(new StaticHandle(c.Get<SettlementDoorComponent>().StaticHandleValue));
            if (c.Has<BreakableWindowComponent>() && c.Get<BreakableWindowComponent>().StaticHandleValue >= 0)
                _bepu.RemoveStatic(new StaticHandle(c.Get<BreakableWindowComponent>().StaticHandleValue));
            DespawnEntity(c);
        }
    }

    private ulong ComputeHash(in SettlementComponent c)
    {
        ulong h = 14695981039346656037UL;
        void Mix(ulong v) { h ^= v; h *= 1099511628211UL; }
        Mix((ulong)(c.On?.GetHashCode() ?? 0));
        Mix(_kitHash);
        Mix((ulong)c.Style);
        Mix((ulong)c.RoadClass);
        Mix((ulong)BitConverter.SingleToInt32Bits(c.RoadWidth));
        Mix((ulong)BitConverter.SingleToInt32Bits(c.Density));
        Mix((ulong)c.Seed);
        Mix(c.AutoRoute ? 1UL : 0UL);
        if (c.Nodes != null)
            foreach (var n in c.Nodes)
            {
                Mix((ulong)n.Id);
                Mix((ulong)BitConverter.DoubleToInt64Bits(n.Latitude));
                Mix((ulong)BitConverter.DoubleToInt64Bits(n.Longitude));
                Mix((ulong)BitConverter.SingleToInt32Bits(n.X));
                Mix((ulong)BitConverter.SingleToInt32Bits(n.Z));
            }
        if (c.Edges != null)
            foreach (var e in c.Edges)
            {
                Mix((ulong)e.A);
                Mix((ulong)e.B);
                Mix((ulong)BitConverter.SingleToInt32Bits(e.Width));
            }
        if (c.Overrides != null)
            foreach (var o in c.Overrides)
            {
                Mix((ulong)(o.LotKey?.GetHashCode() ?? 0));
                Mix((ulong)o.Action);
                Mix((ulong)(o.BuildingId?.GetHashCode() ?? 0));
                Mix((ulong)BitConverter.SingleToInt32Bits(o.YawOffset));
            }
        return h;
    }
}

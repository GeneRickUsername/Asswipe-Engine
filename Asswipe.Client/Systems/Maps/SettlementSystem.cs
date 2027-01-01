using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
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
        public readonly List<Entity> Children = new();
        public readonly List<uint> DynamicMeshes = new();
        public readonly List<StaticHandle> Statics = new();
    }

    private readonly Dictionary<Entity, BuiltSettlement> _built = new();
    private readonly Dictionary<BuildingArchetype, (uint MeshId, SettlementMeshBuilder.BuildingSpec Spec)> _archCache = new();
    private readonly Dictionary<(int Wcm, int Hcm, bool Arched), uint> _doorMeshCache = new();
    private readonly Dictionary<(int Wcm, int Hcm), uint> _glassMeshCache = new();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Settlements, (Entity e) => _scratch.Add(e));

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
            var gradePads = BuildTerrainGradePads(plan, comp.RoadClass != SettlementRoadClass.Dirt, surface.Ground, surface.Frame);
            if (gradePads.Count > 0)
            {
                surface.Ground.SetGradePads(gradeOwnerId, gradePads);
                state.GradedGround = surface.Ground;
                state.GradeOwnerId = gradeOwnerId;
                ConformSurfaceGeometryToGradedGround(plan, surface.Ground, surface.Frame);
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
        var glassSlotList = new List<MaterialSlot>
        {
            // Cool blue-tinted Old-World leaded glass matching the reference painting (drawn by ray-traced GlassPass!)
            new(SurfaceMaterial.Glass, new Vector3(0.68f, 0.85f, 0.90f), Vector3.One, Vector3.One, dirty: 0.06f) { Ior = 1.03f }
        };

        int lotIdx = 0;
        foreach (var lot in plan.Buildings)
        {
            if (!Enum.TryParse<BuildingArchetype>(lot.Archetype, ignoreCase: true, out var arch))
                arch = BuildingArchetype.CottageSmall;
            var (meshId, spec) = GetOrBuildArchetype(arch);
            bool isTown = string.Equals(lot.TrimStyle, "ArchTown", StringComparison.OrdinalIgnoreCase);
            var mat = isTown ? townMat : villageMat;
            // Per-instance G-Buffer mega-material palette (sunlit ochre, apricot, cream, terracotta, honey-gold) — zero albedo VRAM!
            var archSlots = BuildArchSlots(isTown, comp.Seed + lotIdx * 131 + lot.LotKey.GetHashCode());
            lotIdx++;
            var ent = SpawnRenderChild(lot.Position, lot.Rotation, meshId, mat, archSlots);
            state.Children.Add(ent);

            // Compound wall/floor/roof colliders: never blocks doorways or cutout windows!
            foreach (var box in spec.Colliders)
            {
                var colWorld = lot.Position + Vector3.Transform(box.Center, lot.Rotation).ToDouble();
                var handle = _bepu.AddStaticBox(colWorld, lot.Rotation, box.Size);
                _bepu.SetStaticOwner(handle, ent);
                state.Statics.Add(handle);
            }

            // Real hinged wooden doors mounted on their left jamb!
            foreach (var door in spec.Doors)
            {
                var hingeWorld = lot.Position + Vector3.Transform(door.HingeLocal, lot.Rotation).ToDouble();
                var doorRot = Quaternion.Normalize(lot.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, door.YawDeg * (MathF.PI / 180f)));
                uint doorMeshId = GetOrBuildDoorMesh(door.Width, door.Height, 0.09f, door.Arched);
                var doorEnt = SpawnRenderChild(hingeWorld, doorRot, doorMeshId, mat, archSlots);
                var leafCenter = hingeWorld + Vector3.Transform(new Vector3(door.Width * 0.5f, door.Height * 0.5f, 0f), doorRot).ToDouble();
                var dHandle = _bepu.AddStaticBox(leafCenter, doorRot, new Vector3(door.Width, door.Height, 0.12f));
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
                state.Children.Add(doorEnt);
                doorCount++;
            }

            // Real breakable refractive glass panes rendered by GlassPass (ONE shared unit 1x1x1 glass mesh scaled per window -> 1 instanced draw call!)
            uint unitGlassMeshId = GetOrBuildUnitGlassMesh();
            foreach (var win in spec.Windows)
            {
                var winWorld = lot.Position + Vector3.Transform(win.CenterLocal, lot.Rotation).ToDouble();
                var winRot = Quaternion.Normalize(lot.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, win.YawDeg * (MathF.PI / 180f)));
                var winEnt = SpawnGlassChild(winWorld, winRot, new Vector3(win.Width, win.Height, 0.04f), unitGlassMeshId, glassSlotList);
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
                state.Children.Add(winEnt);
                glassCount++;
            }
        }

        // 4. Spawn street-dressing props (lamps, market stalls, wells)
        var propSlots = BuildArchSlots(comp.Style != SettlementStyle.Village, comp.Seed ^ 0x55AA);
        foreach (var prop in plan.Props)
        {
            if (!Enum.TryParse<BuildingArchetype>(prop.Archetype, ignoreCase: true, out var arch))
                continue;
            var (meshId, spec) = GetOrBuildArchetype(arch);
            var mat = string.Equals(prop.TrimStyle, "ArchTown", StringComparison.OrdinalIgnoreCase) ? townMat : villageMat;
            var ent = SpawnRenderChild(prop.Position, prop.Rotation, meshId, mat, propSlots);
            state.Children.Add(ent);
            foreach (var box in spec.Colliders)
            {
                var colWorld = prop.Position + Vector3.Transform(box.Center, prop.Rotation).ToDouble();
                var handle = _bepu.AddStaticBox(colWorld, prop.Rotation, box.Size);
                _bepu.SetStaticOwner(handle, ent);
                state.Statics.Add(handle);
            }
        }

        // 5. Two-tier foliage masking:
        //    - Tier A (Macro trees/bushes/boulders ONLY): wide clearings from plan.Clearings so trees never clip roofs or roads,
        //      while leaving biome grass 100% untouched around and between every house!
        //    - Tier B (Exact tight footprint masks for ALL foliage including MeadowGrass): exact oriented boxes/cylinders hugging
        //      building walls, road curbs, town squares, and mud/cobble alleyways so grass grows right up to walls & road edges!
        static List<string> MacroTreeRockList() => new() { "OakTree", "PineTree", "PalmTree", "AcaciaTree", "ForestBush", "RockBoulder" };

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

        // Tier A: Tree / Bush / Boulder clearance (leaves MeadowGrass completely free to grow right up to walls & roads!)
        var emittedTreeClearings = new List<Vector3D<double>>(plan.Clearings.Count);
        foreach (var pad in plan.Clearings)
        {
            bool tooClose = false;
            for (int k = 0; k < emittedTreeClearings.Count; k++)
                if ((pad.Position - emittedTreeClearings[k]).LengthSquared < 64.0) { tooClose = true; break; }
            if (tooClose) continue;
            emittedTreeClearings.Add(pad.Position);
            EmitZone(pad.Position, Quaternion.Identity, FoliageZoneShape.Sphere, pad.Radius, new Vector3(pad.Radius), falloff: 2.5f, priority: 10, densityMult: 1f, excludeSpecies: MacroTreeRockList());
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
        void EmitRibbonMasks(IReadOnlyList<SettlementPlanner.RoadPoint> stations, float halfWidth)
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
                    EmitZone(mid, rot, FoliageZoneShape.Box, half.Length(), half, falloff: 0.28f, priority: 20, densityMult: 0f, excludeSpecies: null);
                    tightMaskCount++;
                }
                i = j;
            }
        }

        // Tier B2: Exact main road + sidewalk curb footprints (grass grows right up to the outer sidewalk/road edge!)
        bool pavedRoad = roadSurface is RoadSurfaceKind.Cobble or RoadSurfaceKind.Asphalt;
        foreach (var ribbon in plan.Roads)
        {
            float halfW = ribbon.Width * 0.5f + (pavedRoad ? 1.42f : 0.25f);
            EmitRibbonMasks(ribbon.Stations, halfW);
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
    private static List<MaterialSlot> BuildArchSlots(bool isTown, int variantHash)
    {
        uint h = unchecked((uint)variantHash * 2654435761u);
        int pal = (int)(h % 6u);
        float grime = 0.08f + ((h >> 8) & 15u) / 15f * 0.16f;

        // Authentic chalky Old-World European limewash / adobe (Kalkputz) palettes in LINEAR RGB
        // (warm ivory limestone, chalky cream parchment, dusty terracotta-rose, pale ochre-wash, stone putty, soft apricot-cream — zero plywood yellow!)
        (Vector3 wallA, Vector3 wallB, Vector3 wallC) = pal switch
        {
            0 => (new Vector3(0.56f, 0.50f, 0.40f), new Vector3(0.74f, 0.68f, 0.56f), new Vector3(0.24f, 0.17f, 0.11f)), // Warm Ivory Limestone
            1 => (new Vector3(0.60f, 0.52f, 0.37f), new Vector3(0.76f, 0.68f, 0.52f), new Vector3(0.28f, 0.19f, 0.12f)), // Chalky Cream Parchment
            2 => (new Vector3(0.50f, 0.25f, 0.17f), new Vector3(0.66f, 0.38f, 0.27f), new Vector3(0.22f, 0.11f, 0.07f)), // Dusty Terracotta-Rose
            3 => (new Vector3(0.58f, 0.42f, 0.24f), new Vector3(0.74f, 0.56f, 0.35f), new Vector3(0.26f, 0.16f, 0.09f)), // Pale Sunlit Ochre-Wash
            4 => (new Vector3(0.45f, 0.42f, 0.36f), new Vector3(0.62f, 0.58f, 0.50f), new Vector3(0.20f, 0.17f, 0.13f)), // Warm Limestone Putty
            _ => (new Vector3(0.60f, 0.42f, 0.30f), new Vector3(0.76f, 0.58f, 0.44f), new Vector3(0.26f, 0.16f, 0.10f))  // Soft Apricot Limewash
        };

        // Deep saturated linear terracotta / cinnabar barrel roof tiles
        Vector3 roofA = (pal & 1) == 0 ? new Vector3(0.42f, 0.070f, 0.016f) : new Vector3(0.32f, 0.055f, 0.015f);
        Vector3 roofB = (pal & 1) == 0 ? new Vector3(0.66f, 0.185f, 0.028f) : new Vector3(0.54f, 0.135f, 0.025f);
        Vector3 roofC = new Vector3(0.16f, 0.032f, 0.012f);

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

    private (uint MeshId, SettlementMeshBuilder.BuildingSpec Spec) GetOrBuildArchetype(BuildingArchetype arch)
    {
        if (_archCache.TryGetValue(arch, out var cached) && _meshes.GetMesh(cached.MeshId) != null)
            return cached;
        var spec = SettlementMeshBuilder.BuildBuilding(arch);
        uint id = _meshes.UploadDynamicMesh(spec.Vertices, spec.Indices);
        _meshes.GetMesh(id)?.AddRef();
        return _archCache[arch] = (id, spec);
    }

    private uint GetOrBuildDoorMesh(float width, float height, float thickness, bool arched)
    {
        var key = ((int)MathF.Round(width * 100f), (int)MathF.Round(height * 100f), arched);
        if (_doorMeshCache.TryGetValue(key, out uint existing) && _meshes.GetMesh(existing) != null)
            return existing;
        var (verts, inds) = SettlementMeshBuilder.BuildDoorMesh(width, height, thickness, arched);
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

    private static List<TerrainGradePad> BuildTerrainGradePads(
        SettlementPlanner.Plan plan,
        bool pavedRoad,
        PlanetGround ground,
        in PlanetFrame frame)
    {
        var pads = new List<TerrainGradePad>(plan.Buildings.Count + plan.Squares.Count + plan.Hubs.Count + plan.Roads.Count * 8);
        var invTurn = Quaternion.Inverse(frame.TurnFloat);

        // 1. Sloped hillside road benches (PriorityRoad): keep cross-section level while following road grade smoothly!
        foreach (var ribbon in plan.Roads)
        {
            if (ribbon.Stations.Count < 2) continue;
            double halfW = ribbon.Width * 0.5 + (pavedRoad ? 1.65 : 0.65);
            int i = 0;
            while (i < ribbon.Stations.Count - 1)
            {
                int j = i + 1;
                var startPt = ribbon.Stations[i].Position;
                var startUp = ribbon.Stations[i].Up;
                while (j + 1 < ribbon.Stations.Count)
                {
                    var cand = ribbon.Stations[j + 1].Position;
                    if ((cand - startPt).Length > 9.5) break;
                    var chord = (cand - startPt).ToFloat();
                    chord -= startUp * Vector3.Dot(chord, startUp);
                    float cLen = chord.Length();
                    if (cLen < 0.25f) { j++; continue; }
                    var cDir = chord / cLen;
                    bool straight = true;
                    for (int k = i + 1; k <= j; k++)
                    {
                        var rel = (ribbon.Stations[k].Position - startPt).ToFloat();
                        rel -= startUp * Vector3.Dot(rel, startUp);
                        float along = Vector3.Dot(rel, cDir);
                        if ((rel - cDir * along).Length() > 0.28f) { straight = false; break; }
                    }
                    if (!straight) break;
                    j++;
                }

                // Tuck roadbed cleanly (-0.14 m paved / -0.09 m dirt) so road ribbons & flush dirt tracks ride cleanly
                // above LOD0/LOD1 terrain triangles while sitting naturally level with the surrounding grass lawn!
                double tuck = pavedRoad ? 0.14 : 0.09;
                var pA = frame.In(ribbon.Stations[i].Position) - Vector3.Transform(ribbon.Stations[i].Up, invTurn).ToDouble() * tuck;
                var pB = frame.In(ribbon.Stations[j].Position) - Vector3.Transform(ribbon.Stations[j].Up, invTurn).ToDouble() * tuck;
                pads.Add(TerrainGradePad.CreateRoadBench(pA, pB, halfW, blendMeters: 3.6, ground.Radius, TerrainGradePad.PriorityRoad));
                i = j;
            }
        }

        // 2. Intersection hubs & Town Squares (PrioritySquare)
        foreach (var hub in plan.Hubs)
        {
            var localPos = frame.In(hub.Position);
            var localUp = localPos.Length > 1e-6 ? Vector3D.Normalize(localPos) : Vector3D<double>.UnitY;
            var localRot = Quaternion.Normalize(invTurn * hub.Rotation);
            var axX = Vector3.Transform(Vector3.UnitX, localRot).ToDouble();
            var axZ = Vector3.Transform(Vector3.UnitZ, localRot).ToDouble();
            double r = hub.Radius + 0.45;
            pads.Add(TerrainGradePad.CreateLevel(
                localPos - localUp * 0.09, axX, axZ, r, r,
                blendMeters: 3.5, ground.Radius, TerrainGradePad.PrioritySquare, cornerRadius: r * 0.85));
        }
        foreach (var sq in plan.Squares)
        {
            var localPos = frame.In(sq.Center);
            var localUp = localPos.Length > 1e-6 ? Vector3D.Normalize(localPos) : Vector3D<double>.UnitY;
            var axX = Vector3.Transform(sq.TangentU, invTurn).ToDouble();
            var axZ = Vector3.Transform(sq.TangentV, invTurn).ToDouble();
            double halfR = Math.Max(4.0, sq.Radius * 0.92);
            pads.Add(TerrainGradePad.CreateLevel(
                localPos - localUp * 0.10, axX, axZ, halfR, halfR,
                blendMeters: 5.5, ground.Radius, TerrainGradePad.PrioritySquare, cornerRadius: halfR * 0.40));
        }

        // 3. Flat cut-and-fill pads under every enterable building (PriorityBuilding):
        //    lot.Position sits at y = 0 (plinth base) while interior FloorY = 0.24 m; grading to +0.08 m embeds the
        //    foundation plinth snugly into flat ground on all 4 sides while keeping terrain 16 cm below every interior floor!
        foreach (var lot in plan.Buildings)
        {
            var localPos = frame.In(lot.Position);
            var localUp = localPos.Length > 1e-6 ? Vector3D.Normalize(localPos) : Vector3D<double>.UnitY;
            var localRot = Quaternion.Normalize(invTurn * lot.Rotation);
            var axX = Vector3.Transform(Vector3.UnitX, localRot).ToDouble();
            var axZ = Vector3.Transform(Vector3.UnitZ, localRot).ToDouble();
            double halfX = Math.Max(1.8, lot.Footprint.X * 0.5 + 0.42);
            double halfZ = Math.Max(1.8, lot.Footprint.Y * 0.5 + 0.42);
            pads.Add(TerrainGradePad.CreateLevel(
                localPos + localUp * 0.08, axX, axZ, halfX, halfZ,
                blendMeters: 1.65, ground.Radius, TerrainGradePad.PriorityBuilding, cornerRadius: 0.65));
        }

        return pads;
    }

    /// <summary>
    /// Re-projects ground-hugging town square rings and alleyway ribbons onto the newly graded <see cref="PlanetGround"/>
    /// so plazas and alleys sit flush on freshly cut house pads and sloped embankments with zero gaps or clipping.
    /// </summary>
    private static void ConformSurfaceGeometryToGradedGround(SettlementPlanner.Plan plan, PlanetGround ground, PlanetFrame frame)
    {
        Vector3D<double> Snap(in Vector3D<double> worldPos, double extraMeters = 0.0)
        {
            var local = frame.In(worldPos);
            double len = local.Length;
            if (len < 1e-6) return worldPos;
            var dir = local / len;
            float surfH = MathF.Max(ground.HeightOf(dir), ground.Underfoot(dir));
            return frame.Out(dir * (ground.Radius + surfH + extraMeters));
        }

        foreach (var ribbon in plan.Roads)
        {
            for (int i = 0; i < ribbon.Stations.Count; i++)
            {
                var st = ribbon.Stations[i];
                ribbon.Stations[i] = st with { Position = Snap(st.Position, 0.04) };
            }
        }

        for (int i = 0; i < plan.Hubs.Count; i++)
        {
            var h = plan.Hubs[i];
            plan.Hubs[i] = h with { Position = Snap(h.Position, 0.04) };
        }

        foreach (var sq in plan.Squares)
        {
            sq.Center = Snap(sq.Center, 0.10);
            for (int i = 0; i < sq.RingInner.Count; i++) sq.RingInner[i] = Snap(sq.RingInner[i], 0.10);
            for (int i = 0; i < sq.RingOuter.Count; i++) sq.RingOuter[i] = Snap(sq.RingOuter[i], 0.10);
        }

        foreach (var alley in plan.Alleyways)
        {
            for (int i = 0; i < alley.Stations.Count; i++)
            {
                var st = alley.Stations[i];
                alley.Stations[i] = st with { Position = Snap(st.Position, 0.06) };
            }
        }
    }

    private void TearDown(Entity owner)
    {
        if (!_built.Remove(owner, out var b)) return;
        b.GradedGround?.ClearGradePads(b.GradeOwnerId);
        foreach (var h in b.Statics) _bepu.RemoveStatic(h);
        foreach (var c in b.Children)
        {
            if (!c.IsAlive()) continue;
            if (c.Has<SettlementDoorComponent>() && c.Get<SettlementDoorComponent>().StaticHandleValue >= 0)
                _bepu.RemoveStatic(new StaticHandle(c.Get<SettlementDoorComponent>().StaticHandleValue));
            if (c.Has<BreakableWindowComponent>() && c.Get<BreakableWindowComponent>().StaticHandleValue >= 0)
                _bepu.RemoveStatic(new StaticHandle(c.Get<BreakableWindowComponent>().StaticHandleValue));
            DespawnEntity(c);
        }
        foreach (var id in b.DynamicMeshes) _meshes.UnloadMesh(id);
    }

    private static ulong ComputeHash(in SettlementComponent c)
    {
        ulong h = 14695981039346656037UL;
        void Mix(ulong v) { h ^= v; h *= 1099511628211UL; }
        Mix((ulong)(c.On?.GetHashCode() ?? 0));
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

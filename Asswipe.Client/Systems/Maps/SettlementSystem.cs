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
        public SettlementPlanner.Plan Plan = new();
        public readonly List<Entity> Children = new();
        public readonly List<uint> DynamicMeshes = new();
        public readonly List<StaticHandle> Statics = new();
    }

    private readonly Dictionary<Entity, BuiltSettlement> _built = new();
    private readonly Dictionary<BuildingArchetype, (uint MeshId, Vector3 ColSize, Vector3 ColCenter)> _archCache = new();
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
            double sea = pComp.WaterLevelRatio * pComp.MaxElevationInMeters;
            surface = new SettlementPlanner.SurfaceContext(g, frame, sea, IsPlanet: true);
        }
        else
        {
            surface = new SettlementPlanner.SurfaceContext(null, default, -1000.0, IsPlanet: false);
        }

        var kit = Proto.EnumeratePrototypes<SettlementBuildingPrototype>().ToList();
        var plan = SettlementPlanner.Build(comp, surface, kit);
        state.Plan = plan;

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

        // 1. Spawn conforming road ribbon meshes + deck colliders
        foreach (var ribbon in plan.Roads)
        {
            if (ribbon.Stations.Count < 2) continue;
            var localStations = new List<SettlementMeshBuilder.RoadStation>(ribbon.Stations.Count);
            foreach (var st in ribbon.Stations)
                localStations.Add(new SettlementMeshBuilder.RoadStation((st.Position - plan.Anchor).ToFloat(), st.Up, st.Right, st.DistanceMeters));

            var (verts, inds) = SettlementMeshBuilder.BuildRoadRibbon(localStations, ribbon.Width, roadSurface);
            if (verts.Length == 0) continue;

            uint meshId = _meshes.UploadDynamicMesh(verts, inds);
            _meshes.GetMesh(meshId)?.AddRef();
            state.DynamicMeshes.Add(meshId);
            state.Children.Add(SpawnRenderChild(plan.Anchor, Quaternion.Identity, meshId, roadMat));

            // Add lightweight walkable road-deck colliders every ~6 m
            for (int i = 0; i < ribbon.Stations.Count - 1; i++)
            {
                var a = ribbon.Stations[i];
                var b = ribbon.Stations[i + 1];
                var mid = (a.Position + b.Position) * 0.5;
                var seg = (b.Position - a.Position).ToFloat();
                float len = seg.Length();
                if (len < 0.25f) continue;
                var up = Vector3.Normalize(a.Up + b.Up);
                var fwd = seg / len;
                var right = Vector3.Normalize(Vector3.Cross(up, fwd));
                fwd = Vector3.Normalize(Vector3.Cross(right, up));
                var rot = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                    right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, fwd.X, fwd.Y, fwd.Z, 0, 0, 0, 0, 1)));
                var h = _bepu.AddStaticBox(mid - (up * 0.14f).ToDouble(), rot, new Vector3(ribbon.Width + 2.4f, 0.45f, len + 0.5f));
                state.Statics.Add(h);
            }
        }

        // 2. Spawn circular intersection hubs
        foreach (var hub in plan.Hubs)
        {
            var (verts, inds) = SettlementMeshBuilder.BuildIntersectionHub(hub.Radius, roadSurface);
            if (verts.Length == 0) continue;
            uint meshId = _meshes.UploadDynamicMesh(verts, inds);
            _meshes.GetMesh(meshId)?.AddRef();
            state.DynamicMeshes.Add(meshId);
            state.Children.Add(SpawnRenderChild(hub.Position, hub.Rotation, meshId, roadMat));
        }

        // 3. Spawn instanced trim-sheeted modular buildings + static colliders
        foreach (var lot in plan.Buildings)
        {
            if (!Enum.TryParse<BuildingArchetype>(lot.Archetype, ignoreCase: true, out var arch))
                arch = BuildingArchetype.CottageSmall;
            var (meshId, colSize, colCenter) = GetOrBuildArchetype(arch);
            var mat = string.Equals(lot.TrimStyle, "ArchTown", StringComparison.OrdinalIgnoreCase) ? townMat : villageMat;
            var ent = SpawnRenderChild(lot.Position, lot.Rotation, meshId, mat);
            state.Children.Add(ent);

            var colWorld = lot.Position + Vector3.Transform(colCenter, lot.Rotation).ToDouble();
            var handle = _bepu.AddStaticBox(colWorld, lot.Rotation, colSize);
            _bepu.SetStaticOwner(handle, ent);
            state.Statics.Add(handle);
        }

        // 4. Spawn street-dressing props (lamps, market stalls, wells)
        foreach (var prop in plan.Props)
        {
            if (!Enum.TryParse<BuildingArchetype>(prop.Archetype, ignoreCase: true, out var arch))
                continue;
            var (meshId, colSize, colCenter) = GetOrBuildArchetype(arch);
            var mat = string.Equals(prop.TrimStyle, "ArchTown", StringComparison.OrdinalIgnoreCase) ? townMat : villageMat;
            var ent = SpawnRenderChild(prop.Position, prop.Rotation, meshId, mat);
            state.Children.Add(ent);
            var colWorld = prop.Position + Vector3.Transform(colCenter, prop.Rotation).ToDouble();
            var handle = _bepu.AddStaticBox(colWorld, prop.Rotation, colSize);
            _bepu.SetStaticOwner(handle, ent);
            state.Statics.Add(handle);
        }

        // 5. Spawn deduplicated FoliageZoneComponent clearings along roads & lots so trees/grass part cleanly!
        var emittedClearings = new List<Vector3D<double>>(plan.Clearings.Count);
        foreach (var pad in plan.Clearings)
        {
            bool tooClose = false;
            for (int k = 0; k < emittedClearings.Count; k++)
                if ((pad.Position - emittedClearings[k]).LengthSquared < 64.0) { tooClose = true; break; }
            if (tooClose) continue;
            emittedClearings.Add(pad.Position);

            var fz = SpawnEntity();
            AddComponent(fz, new TransformComponent { Position = pad.Position, Rotation = Quaternion.Identity, Scale = Vector3.One });
            AddComponent(fz, new TransformDirtyComponent());
            AddComponent(fz, new FoliageZoneComponent
            {
                Shape = FoliageZoneShape.Sphere,
                Radius = pad.Radius,
                HalfExtents = new Vector3(pad.Radius, pad.Radius, pad.Radius),
                Falloff = 3.5f,
                Priority = 15,
                DensityMultiplier = 0f,
                ScaleMultiplier = 1f
            });
            _maps.Adopt(fz, owner);
            state.Children.Add(fz);
        }

        LogInfo($"Built settlement ({comp.Style}, {comp.RoadClass}): {plan.Roads.Count} roads, {plan.Buildings.Count} buildings, {plan.Props.Count} props, {emittedClearings.Count} foliage clearings.");
    }

    private Entity SpawnRenderChild(in Vector3D<double> pos, Quaternion rot, uint meshId, Silk.NET.Vulkan.DescriptorSet matSet)
    {
        var e = SpawnEntity();
        AddComponent(e, new TransformComponent { Position = pos, Rotation = rot, Scale = Vector3.One });
        AddComponent(e, new TransformDirtyComponent());
        AddComponent(e, new RenderMeshComponent { MeshId = meshId });
        AddComponent(e, new MaterialComponent { DescriptorSet = matSet });
        _maps.Adopt(e);
        return e;
    }

    private (uint MeshId, Vector3 ColSize, Vector3 ColCenter) GetOrBuildArchetype(BuildingArchetype arch)
    {
        if (_archCache.TryGetValue(arch, out var cached) && _meshes.GetMesh(cached.MeshId) != null)
            return cached;
        var (verts, inds, colSize, colCenter) = SettlementMeshBuilder.BuildBuilding(arch);
        uint id = _meshes.UploadDynamicMesh(verts, inds);
        _meshes.GetMesh(id)?.AddRef();
        return _archCache[arch] = (id, colSize, colCenter);
    }

    private void TearDown(Entity owner)
    {
        if (!_built.Remove(owner, out var b)) return;
        foreach (var h in b.Statics) _bepu.RemoveStatic(h);
        foreach (var c in b.Children) if (c.IsAlive()) DespawnEntity(c);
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

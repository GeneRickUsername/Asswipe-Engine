using System.Collections.Concurrent;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Foliage;
using Asswipe.Client.Graphics.Ground;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Nature;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Nature;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ground;

/// <summary>
/// Streams planetary trees, shrubs, and boulders around the camera on background threads, pre-resolves each scattered
/// cell into dense index-addressed structs (zero string dictionary lookups and zero double-precision transforms in the
/// per-frame hot loop), classifies visible instances into LOD0 3D vs auto-baked 8×8 hemi-octahedral impostors, uploads
/// them to <see cref="FoliageRenderPass"/>, and submits nearby LOD0 trees/boulders into <see cref="SceneRayTracingManager.Foliage"/>.
/// </summary>
public sealed class FoliageRenderSystem : EntitySystem, IDisposable
{
    private const double MacroStreamRadius = 1050.0;
    private const double ClutterStreamRadius = 56.0;
    private const double ShadowCasterRadius = 45.0;
    private const int MaxShadowCasters = 32;
    private const int MaxConcurrentJobs = 8;
    private const int MaxCachedCells = 1800;

    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private VulkanTextureManager _textures = default!;
    [Dependency] private FoliageRenderPass _pass = default!;
    [Dependency] private SceneRayTracingManager _rays = default!;

    private static readonly QueryDescription PlanetsQuery = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();
    private static readonly QueryDescription ActorsQuery = new QueryDescription().WithAll<SkeletonComponent, TransformComponent>();

    /// <summary>Pre-resolved per-instance record baked once when a cell finishes scattering (eliminates per-frame string lookups &amp; bounds math).</summary>
    private struct ResolvedInstance
    {
        public int SpeciesIdx;
        public Vector3D<double> PlanetLocalPos;
        public Quaternion PlanetLocalRot;
        public Vector3 BoundsCenterLocal;
        public Vector4 TintPhase;
        public float Scale;
        public float CullRadius;
        public float Lod0Dist;
        public float FadeBand;
        public float ImpostorDist;
        public float MaxDistSq;
        public float Shelter;
        public byte Flags; // bit0=hasImpostor, bit1=castShadows
    }

    private sealed class CachedCell
    {
        public FoliageCellKey Key;
        public Vector3D<double> SphereCenter;
        public Vector3D<double> BoundsCenter;
        public float BoundsRadius;
        public double ScanDistSq;
        public ResolvedInstance[]? Resolved;
        public int ZoneFingerprint;
        public int OverrideVersion;
        public int LastUsedFrame;
        public bool Building;
    }

    private sealed class PlanetFoliageCache
    {
        public readonly Dictionary<FoliageCellKey, CachedCell> Cells = new();
        public readonly List<CachedCell> NearbyMacro = new(512);
        public readonly List<CachedCell> NearbyClutter = new(64);
        public Vector3D<double> LastMacroScanEye;
        public Vector3D<double> LastClutterScanEye;
        public BiomePrototype[] Biomes = Array.Empty<BiomePrototype>();
        public FoliageZoneSnapshot Zones = FoliageZoneSnapshot.Empty;
        public int LastZoneCheckFrame = -100;
    }

    /// <summary>The plants that stand on their own this frame (<see cref="Show"/>).</summary>
    private readonly List<(int Species, Vector3D<double> At, Quaternion Turn, float Scale)> _single = [];
    /// <summary>Snapshot of the last frame's standalone / Plant Editor plants kept alive into the Overlay phase for debug visualization.</summary>
    private readonly List<(int Species, Vector3D<double> At, Quaternion Turn, float Scale)> _lastSingle = [];

    private FoliageModelLoader? _loader;
    private Dictionary<string, FoliageSpeciesPrototype> _speciesDict = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> _speciesToIdx = new(StringComparer.OrdinalIgnoreCase);
    private FoliageSpeciesPrototype[] _speciesArr = Array.Empty<FoliageSpeciesPrototype>();
    private FoliageModelAsset?[] _modelsArr = Array.Empty<FoliageModelAsset?>();
    private List<GpuFoliageInstance>[] _lod0Lists = Array.Empty<List<GpuFoliageInstance>>();
    private List<Vector4>[] _lod0Bounds = Array.Empty<List<Vector4>>();
    private List<GpuFoliageInstance>[] _impLists = Array.Empty<List<GpuFoliageInstance>>();
    private List<Vector4>[] _impBounds = Array.Empty<List<Vector4>>();

    private readonly Dictionary<Entity, PlanetFoliageCache> _planets = new();
    private readonly ConcurrentQueue<(Entity Planet, FoliageCellKey Key, List<FoliageInstance> Instances, int ZoneFp, int OverrideVer)> _completed = new();
    private int _inflightJobs;
    private int _frame;

    private readonly GpuFoliageInstance[] _staging = new GpuFoliageInstance[FoliageRenderPass.MaxInstancesPerFrame];
    private readonly GpuFoliageCullMeta[] _stagingMeta = new GpuFoliageCullMeta[FoliageRenderPass.MaxInstancesPerFrame];
    private readonly List<FoliageRenderPass.Batch> _lod0Batches = new(16);
    private readonly List<FoliageRenderPass.Batch> _impBatches = new(16);
    private readonly List<(uint SolidMeshId, uint CanopyMeshId, Matrix4x4 Place, Vector3 Color, float DistSq)> _shadowCandidates = new(128);

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Runs right after GroundDrawSystem (-15) and before VulkanRenderSystem (0).</summary>
    public override int Order => -14;

    /// <summary>The species whose models were drawn in the last frame.</summary>
    public IEnumerable<string> LastDrawn => _lod0Batches.Select(b => b.Model.Species.ID);

    /// <summary>Can be toggled in tests or settings.</summary>
    public bool Enabled { get; set; } = true;

    public override void Update(float deltaTime)
    {
        _frame++;
        _rays.Foliage.Clear();

        if (!Enabled)
        {
            _single.Clear();
            _pass.Stage(_staging, 0, Array.Empty<FoliageRenderPass.Batch>(), Array.Empty<FoliageRenderPass.Batch>());
            return;
        }

        EnsureSpeciesLoaded();
        if (_speciesArr.Length == 0)
        {
            _pass.Stage(_staging, 0, Array.Empty<FoliageRenderPass.Batch>(), Array.Empty<FoliageRenderPass.Batch>());
            return;
        }

        // Drain up to 4 completed background cell scatters per frame so rapid camera movement never causes a multi-cell resolve hitch
        int resolvedCount = 0;
        while (resolvedCount < 4 && _completed.TryDequeue(out var done))
        {
            Interlocked.Decrement(ref _inflightJobs);
            if (_planets.TryGetValue(done.Planet, out var pCache) && pCache.Cells.TryGetValue(done.Key, out var cell))
            {
                var resolved = ResolveInstances(done.Instances, pCache.Zones, out var boundsCenter, out float boundsRadius);
                cell.Resolved = resolved;
                cell.BoundsCenter = boundsCenter;
                cell.BoundsRadius = boundsRadius;
                cell.ZoneFingerprint = done.ZoneFp;
                cell.OverrideVersion = done.OverrideVer;
                cell.Building = false;
                resolvedCount++;
            }
        }

        var eye = RenderFrameContext.Eye;
        int camSlot = RenderFrameContext.MapEditorView ? 0 : _spaces.SlotAt(eye);
        bool useFrustum = RenderFrameContext.ViewFromEye != Matrix4X4<double>.Identity;
        Matrix4x4 viewProjEye = useFrustum ? RenderFrameContext.ViewProjectionFrom(eye) : Matrix4x4.Identity;

        for (int s = 0; s < _lod0Lists.Length; s++)
        {
            _lod0Lists[s].Clear();
            _lod0Bounds[s].Clear();
            _impLists[s].Clear();
            _impBounds[s].Clear();
        }
        _shadowCandidates.Clear();

        // Alan Wake 2–style local actor push-through deflection for bushes, ferns, vines & low branches
        Vector4 actorPush = Vector4.Zero;
        if (!RenderFrameContext.MapEditorView)
        {
            float bestDistSq = 64f * 64f;
            Core.World.Query(in ActorsQuery, (ref TransformComponent pt) =>
            {
                Vector3 relActor = (pt.WorldMatrix.GetTranslation() - eye).ToFloat();
                float dSq = relActor.LengthSquared();
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    actorPush = new Vector4(relActor + Vector3.UnitY * 0.85f, 1.35f);
                }
            });
        }
        _pass.ActorPushRelCam = actorPush;

        Core.World.Query(in PlanetsQuery, (Entity planet, ref PlanetComponent comp, ref TransformComponent t) =>
        {
            int pSlot = _spaces.SlotOf(planet);
            if (!_ships.Between(pSlot, camSlot, out SpacePose planetToCam)) return;

            var ground = _ground.Soon(comp);
            if (ground == null) return;

            var frame = GroundSystem.FrameOf(t);
            var eyeInPlanet = frame.In(planetToCam.Back.Of(eye));
            double eyeAlt = eyeInPlanet.Length - ground.Radius;

            // Above orbital canopy cutoff: terrain.frag Tier-3 canopy shading takes over cleanly!
            if (eyeAlt > ground.Highest + MacroStreamRadius + 300.0) return;
            if (eyeInPlanet.Length < 1.0) return;

            var cache = GetOrCreatePlanetCache(planet, comp);
            if (cache.Biomes.Length == 0) return;

            // Refresh authorable FoliageZone + LevelStamp clearing snapshot every 15 frames
            if (_frame - cache.LastZoneCheckFrame >= 15)
            {
                cache.Zones = _ground.BuildFoliageZones(planet, frame);
                cache.LastZoneCheckFrame = _frame;
            }

            var overrides = _ground.FoliageOverridesOf(comp.Seed);
            int overrideVer = overrides.Version;
            var horizon = new GroundHorizon(ground, eyeInPlanet);

            // Single float rotation from planet-local space to camera world space + planet-local SIMD frustum planes
            // (eliminates Vector3.Transform calls on all ~75% off-screen cells & trees!).
            var planetWorldRot = Quaternion.Normalize(planetToCam.TurnFloat * frame.TurnFloat);
            ViewBounds planetFrustum = useFrustum ? new ViewBounds(Matrix4x4.CreateFromQuaternion(planetWorldRot) * viewProjEye) : default;

            // The few cells of small plants around the camera go first: behind the hundreds of cells with trees they would show up seconds late.
            if (eyeAlt < ground.Highest + ClutterStreamRadius + 35.0)
                StreamAndCollectTier(planet, comp, ground, planetWorldRot, eye, eyeInPlanet, horizon, planetFrustum, useFrustum, cache, overrides, overrideVer, PlanetFoliage.TierClutter, ClutterStreamRadius);
            StreamAndCollectTier(planet, comp, ground, planetWorldRot, eye, eyeInPlanet, horizon, planetFrustum, useFrustum, cache, overrides, overrideVer, PlanetFoliage.TierMacro, MacroStreamRadius);

            if (cache.Cells.Count > MaxCachedCells && (_frame & 31) == 0)
                EvictOldCells(cache);
        });

        CollectSingle(eye, viewProjEye, useFrustum);

        // Pack staged SSBO + Hi-Z bounding-sphere metadata contiguous by species index (LOD0 batches first, then Impostor batches)
        _lod0Batches.Clear();
        _impBatches.Clear();
        int cursor = 0;
        uint batchIdx = 0;

        for (int s = 0; s < _speciesArr.Length && cursor < FoliageRenderPass.MaxInstancesPerFrame; s++)
        {
            var list = _lod0Lists[s];
            if (list.Count == 0) continue;
            var model = _modelsArr[s];
            if (model == null) continue;

            var bounds = _lod0Bounds[s];
            int take = Math.Min(list.Count, FoliageRenderPass.MaxInstancesPerFrame - cursor);
            uint dstBase = (uint)cursor;
            for (int i = 0; i < take; i++)
            {
                _staging[cursor + i] = list[i];
                _stagingMeta[cursor + i] = new GpuFoliageCullMeta { CenterRadius = bounds[i], DstBase = dstBase, BatchIndex = batchIdx, IsImpostor = 0u };
            }
            _lod0Batches.Add(new FoliageRenderPass.Batch(model, cursor, take));
            cursor += take;
            batchIdx++;
        }

        for (int s = 0; s < _speciesArr.Length && cursor < FoliageRenderPass.MaxInstancesPerFrame; s++)
        {
            var list = _impLists[s];
            if (list.Count == 0) continue;
            var model = _modelsArr[s];
            if (model == null || model.ImpostorAlbedoTexId == 0) continue;

            var bounds = _impBounds[s];
            int take = Math.Min(list.Count, FoliageRenderPass.MaxInstancesPerFrame - cursor);
            uint dstBase = (uint)cursor;
            for (int i = 0; i < take; i++)
            {
                _staging[cursor + i] = list[i];
                _stagingMeta[cursor + i] = new GpuFoliageCullMeta { CenterRadius = bounds[i], DstBase = dstBase, BatchIndex = batchIdx, IsImpostor = 1u };
            }
            _impBatches.Add(new FoliageRenderPass.Batch(model, cursor, take));
            cursor += take;
            batchIdx++;
        }

        _pass.Stage(_staging, _stagingMeta, cursor, _lod0Batches, _impBatches);

        // Submit nearest shadow-casting LOD0 trees/boulders into SceneRayTracingManager.Foliage for hardware RT shadows
        // Solid trunks/rocks use mask 0xFF (cast shadows everywhere); leaf canopies use MaskCanopy (cast shadows onto ground/grass/player
        // while canopy leaf pixels skip opaque leaf-card self-shadowing in hardware via cullMask 0xFD!).
        if (_shadowCandidates.Count > 0)
        {
            if (_shadowCandidates.Count > MaxShadowCasters)
                _shadowCandidates.Sort(static (a, b) => a.DistSq.CompareTo(b.DistSq));
            int n = Math.Min(_shadowCandidates.Count, MaxShadowCasters);
            for (int i = 0; i < n; i++)
            {
                var c = _shadowCandidates[i];
                if (c.SolidMeshId != 0)
                    _rays.Foliage.Add((c.SolidMeshId, c.Place, c.Color, 0xFF));
                if (c.CanopyMeshId != 0)
                    _rays.Foliage.Add((c.CanopyMeshId, c.Place, c.Color, SceneRayTracingManager.MaskCanopy));
            }
        }
    }

    /// <summary>Looks up what drawing a plant takes. Null if it has no model.</summary>
    private ResolvedInstance? Resolve(int sIdx, in Vector3D<double> position, Quaternion rotation, float scale, Vector4 tint, float windPhase, float shelter = 0f)
    {
        var sp = _speciesArr[sIdx];
        var model = _modelsArr[sIdx] ??= _loader!.GetOrLoad(sp);
        if (model == null) return null;

        float lod0 = sp.Lod0Distance;
        float impDist = sp.ImpostorDistance;
        float maxDist = impDist > 0f ? impDist : lod0;
        bool hasImpostor = impDist > lod0 && model.ImpostorAlbedoTexId != 0;
        bool hasShadowMesh = model.ShadowMeshId != 0 || model.ShadowCanopyMeshId != 0;
        return new ResolvedInstance
        {
            SpeciesIdx = sIdx,
            PlanetLocalPos = position,
            PlanetLocalRot = rotation,
            BoundsCenterLocal = Vector3.Transform(model.BoundsCenter * scale, rotation),
            TintPhase = new Vector4(tint.X, tint.Y, tint.Z, windPhase),
            Scale = scale,
            CullRadius = model.BoundsRadius * scale,
            Lod0Dist = lod0,
            FadeBand = MathF.Max(2f, sp.CrossFadeMeters),
            ImpostorDist = impDist,
            MaxDistSq = maxDist * maxDist,
            Shelter = shelter,
            Flags = (byte)((hasImpostor ? 1 : 0) | ((sp.CastShadows && hasShadowMesh) ? 2 : 0))
        };
    }

    private ResolvedInstance[] ResolveInstances(List<FoliageInstance> raw, FoliageZoneSnapshot zones, out Vector3D<double> boundsCenter, out float boundsRadius)
    {
        boundsCenter = default;
        boundsRadius = 0f;
        if (raw.Count == 0) return Array.Empty<ResolvedInstance>();
        var list = new List<ResolvedInstance>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            var inst = raw[i];
            if (!_speciesToIdx.TryGetValue(inst.SpeciesId, out int sIdx)) continue;
            float shelter = zones.WindShelterAt(inst.PlanetLocalPos);
            if (Resolve(sIdx, inst.PlanetLocalPos, inst.PlanetLocalRot, inst.Scale, inst.Tint, inst.WindPhase, shelter) is { } resolved) list.Add(resolved);
        }
        if (list.Count == 0) return Array.Empty<ResolvedInstance>();

        var arr = list.ToArray();
        // Exact elevation-aware 3D bounding sphere enclosing every placed instance in this cell (never underground on mountains!)
        Vector3D<double> sum = default;
        for (int i = 0; i < arr.Length; i++)
            sum += arr[i].PlanetLocalPos + arr[i].BoundsCenterLocal.ToDouble();
        boundsCenter = sum / arr.Length;
        double maxR = 0.0;
        for (int i = 0; i < arr.Length; i++)
        {
            var p = arr[i].PlanetLocalPos + arr[i].BoundsCenterLocal.ToDouble();
            double r = (p - boundsCenter).Length + arr[i].CullRadius + 2.0;
            if (r > maxR) maxR = r;
        }
        boundsRadius = (float)maxR;
        return arr;
    }

    private void StreamAndCollectTier(
        Entity planet,
        in PlanetComponent comp,
        PlanetGround ground,
        Quaternion planetWorldRot,
        in Vector3D<double> eyeWorld,
        in Vector3D<double> eyeInPlanet,
        in GroundHorizon horizon,
        in ViewBounds frustum,
        bool useFrustum,
        PlanetFoliageCache cache,
        FoliageOverrideStore overrides,
        int overrideVer,
        int tier,
        double streamRadius)
    {
        int cellsPerSide = PlanetFoliage.CellsPerSide(ground, tier);
        double cellWidth = PlanetFoliage.CellWidthMeters(ground, tier);
        var horizonLimit = new GroundHorizon.Limit(horizon, cellWidth);
        // Horizontal sphere-projected distance so high mountains (1.8 km - 8.8 km) never penalize nearby foliage streaming!
        var eyeOnSphere = eyeInPlanet * (ground.Radius / eyeInPlanet.Length);
        double maxStreamSq = (streamRadius + cellWidth) * (streamRadius + cellWidth);

        int seed = comp.Seed;
        float relief = comp.MaxElevationInMeters;
        float seaLevel = ground.SeaLevelRatio;
        var zones = cache.Zones;
        int zoneFp = zones.Fingerprint;
        Vector3 eyeWorldF = eyeWorld.ToFloat();

        bool isMacro = tier == PlanetFoliage.TierMacro;
        var activeList = isMacro ? cache.NearbyMacro : cache.NearbyClutter;
        ref var lastEye = ref (isMacro ? ref cache.LastMacroScanEye : ref cache.LastClutterScanEye);
        double rescanDist = isMacro ? 16.0 : 8.0;

        // Only walk the CubeSphere cell dictionary when the camera moves > rescanDist (sorted nearest-first so close trees stream immediately)
        bool needScan = activeList.Count == 0
                     || (eyeInPlanet - lastEye).LengthSquared > rescanDist * rescanDist;

        if (needScan)
        {
            lastEye = eyeInPlanet;
            activeList.Clear();

            var eyeDir = eyeInPlanet / eyeInPlanet.Length;
            var (side, fx, fy) = CubeSphere.Place(eyeDir);
            double cx = (fx + 1.0) * 0.5 * cellsPerSide;
            double cy = (fy + 1.0) * 0.5 * cellsPerSide;
            int cellRadius = Math.Clamp((int)Math.Ceiling(streamRadius / Math.Max(cellWidth, 1.0)), 1, isMacro ? 18 : 5);
            int cellRadSq = (cellRadius + 1) * (cellRadius + 1);
            int baseIx = (int)Math.Floor(cx);
            int baseIy = (int)Math.Floor(cy);

            for (int dy = -cellRadius; dy <= cellRadius; dy++)
            {
                int dy2 = dy * dy;
                for (int dx = -cellRadius; dx <= cellRadius; dx++)
                {
                    if (dx * dx + dy2 > cellRadSq) continue;

                    int ix = baseIx + dx;
                    int iy = baseIy + dy;
                    int cellSide = side, cellX = ix, cellY = iy;
                    if (ix < 0 || iy < 0 || ix >= cellsPerSide || iy >= cellsPerSide)
                    {
                        var wrapDir = CubeSphere.Direction(side, (ix + 0.5) * 2.0 / cellsPerSide - 1.0, (iy + 0.5) * 2.0 / cellsPerSide - 1.0);
                        var (ws, wx, wy) = CubeSphere.Place(wrapDir);
                        cellSide = ws;
                        cellX = Math.Clamp((int)((wx + 1.0) * 0.5 * cellsPerSide), 0, cellsPerSide - 1);
                        cellY = Math.Clamp((int)((wy + 1.0) * 0.5 * cellsPerSide), 0, cellsPerSide - 1);
                    }

                    var key = new FoliageCellKey(tier, cellSide, cellX, cellY);
                    if (!cache.Cells.TryGetValue(key, out var cell))
                    {
                        var center = PlanetFoliage.CellCenterOnSphere(ground, key);
                        double dSq = (center - eyeOnSphere).LengthSquared;
                        if (dSq > maxStreamSq) continue;
                        cache.Cells[key] = cell = new CachedCell { Key = key, SphereCenter = center, ScanDistSq = dSq };
                    }
                    else
                    {
                        double dSq = (cell.SphereCenter - eyeOnSphere).LengthSquared;
                        if (dSq > maxStreamSq) continue;
                        cell.ScanDistSq = dSq;
                    }

                    activeList.Add(cell);
                }
            }

            activeList.Sort(static (a, b) => a.ScanDistSq.CompareTo(b.ScanDistSq));
        }

        // Tight flat-list pass over cached nearby cells (ZERO dictionary lookups, ZERO CubeSphere.Direction trig!)
        for (int cIdx = 0; cIdx < activeList.Count; cIdx++)
        {
            var cell = activeList[cIdx];
            cell.LastUsedFrame = _frame;

            bool stale = cell.Resolved == null || cell.ZoneFingerprint != zoneFp || cell.OverrideVersion != overrideVer;
            if (stale && !cell.Building && Volatile.Read(ref _inflightJobs) < MaxConcurrentJobs)
            {
                cell.Building = true;
                Interlocked.Increment(ref _inflightJobs);
                var key = cell.Key;
                var biomes = cache.Biomes;
                var spDict = _speciesDict;
                Task.Run(() =>
                {
                    var scattered = PlanetFoliage.ScatterCell(ground, seed, relief, seaLevel, biomes, spDict, key, zones, overrides);
                    _completed.Enqueue((planet, key, scattered, zoneFp, overrideVer));
                });
            }

            var resolved = cell.Resolved;
            if (resolved == null || resolved.Length == 0) continue;
            if (horizon.Hides(cell.SphereCenter, horizonLimit)) continue;

            // Fast cell-level SIMD frustum cull using exact elevation-aware 3D instance bounds (never culls highland cells!)
            if (useFrustum)
            {
                var cellRelPlanet = (cell.BoundsCenter - eyeInPlanet).ToFloat();
                if (!frustum.Shows(cellRelPlanet, cell.BoundsRadius)) continue;
            }

            // Hot per-instance loop: ZERO dictionary lookups, ZERO transforms on off-screen trees!
            for (int i = 0; i < resolved.Length; i++)
            {
                ref readonly var inst = ref resolved[i];

                CollectInstance(inst, inst.PlanetLocalPos - eyeInPlanet, planetWorldRot, eyeWorldF, frustum, useFrustum);
            }
        }
    }

    /// <summary>Puts one plant into the lists of what is drawn: as a model, as a flat picture, or both while one fades into the other.</summary>
    /// <param name="dP">Where it is from the eye, before <paramref name="planetWorldRot"/> turns it.</param>
    private void CollectInstance(in ResolvedInstance inst, in Vector3D<double> dP, Quaternion planetWorldRot, Vector3 eyeWorldF, in ViewBounds frustum, bool useFrustum)
    {
        float rx = (float)dP.X, ry = (float)dP.Y, rz = (float)dP.Z;
        float distSq = rx * rx + ry * ry + rz * rz;
        if (distSq > inst.MaxDistSq) return;

        var relPlanet = new Vector3(rx, ry, rz);
        var centerPlanet = relPlanet + inst.BoundsCenterLocal;
        if (useFrustum && !frustum.Shows(centerPlanet, inst.CullRadius + 1.5f)) return;

        Vector3 rel = Vector3.Transform(relPlanet, planetWorldRot);
        Vector3 centerRel = Vector3.Transform(centerPlanet, planetWorldRot);

        float dist = MathF.Sqrt(distSq);
        var worldRot = Quaternion.Normalize(planetWorldRot * inst.PlanetLocalRot);
        float lod0 = inst.Lod0Dist;
        float halfFade = inst.FadeBand * 0.5f;

        // Tier 1 (LOD0 full 3D mesh)
        if (dist < lod0 + halfFade)
        {
            float fade = dist > lod0 - halfFade
                ? Math.Clamp((lod0 + halfFade - dist) / inst.FadeBand, 0f, 1f)
                : 1f;

            if (fade > 0.01f)
            {
                _lod0Lists[inst.SpeciesIdx].Add(new GpuFoliageInstance
                {
                    PosScale = new Vector4(rel, inst.Scale),
                    Rotation = new Vector4(worldRot.X, worldRot.Y, worldRot.Z, worldRot.W),
                    TintPhase = inst.TintPhase,
                    FadeParams = new Vector4(fade, 0f, dist, inst.Shelter)
                });
                _lod0Bounds[inst.SpeciesIdx].Add(new Vector4(centerRel, inst.CullRadius + 0.5f));

                if ((inst.Flags & 2) != 0 && distSq < (float)(ShadowCasterRadius * ShadowCasterRadius))
                {
                    var model = _modelsArr[inst.SpeciesIdx]!;
                    var mWorld = Matrix4x4.CreateScale(inst.Scale)
                               * Matrix4x4.CreateFromQuaternion(worldRot)
                               * Matrix4x4.CreateTranslation(eyeWorldF + rel);
                    _shadowCandidates.Add((model.ShadowMeshId, model.ShadowCanopyMeshId, mWorld, model.ShadowColor * new Vector3(inst.TintPhase.X, inst.TintPhase.Y, inst.TintPhase.Z), distSq));
                }
            }
        }

        // Tier 2 (Auto-baked 8×8 hemi-octahedral impostor from mid-close to horizon)
        if ((inst.Flags & 1) != 0 && dist > lod0 - halfFade)
        {
            float fadeIn = dist < lod0 + halfFade
                ? Math.Clamp((dist - (lod0 - halfFade)) / inst.FadeBand, 0f, 1f)
                : 1f;
            float farFadeSpan = MathF.Min(140f, inst.ImpostorDist * 0.14f);
            float fadeOut = dist > inst.ImpostorDist - farFadeSpan
                ? Math.Clamp((inst.ImpostorDist - dist) / MathF.Max(1f, farFadeSpan), 0f, 1f)
                : 1f;
            float fade = MathF.Min(fadeIn, fadeOut);

            if (fade > 0.01f)
            {
                _impLists[inst.SpeciesIdx].Add(new GpuFoliageInstance
                {
                    PosScale = new Vector4(centerRel, inst.CullRadius),
                    Rotation = new Vector4(worldRot.X, worldRot.Y, worldRot.Z, worldRot.W),
                    TintPhase = inst.TintPhase,
                    FadeParams = new Vector4(fade, 1f, dist, 0f)
                });
                _impBounds[inst.SpeciesIdx].Add(new Vector4(centerRel, inst.CullRadius + 0.5f));
            }
        }
    }

    /// <summary>Draws one plant this frame that isn't scattered. It fades into a flat picture far away like the others.</summary>
    public void Show(string species, in Vector3D<double> at, Quaternion turn, float scale)
    {
        EnsureSpeciesLoaded();
        if (_speciesToIdx.TryGetValue(species, out int index)) _single.Add((index, at, turn, scale));
    }

    private void CollectSingle(in Vector3D<double> eye, in Matrix4x4 viewProjEye, bool useFrustum)
    {
        ViewBounds frustum = useFrustum ? new ViewBounds(viewProjEye) : default;
        _lastSingle.Clear();
        _lastSingle.AddRange(_single);
        foreach (var (index, at, turn, scale) in _single)
            if (Resolve(index, at, turn, scale, Vector4.One, 0f) is { } inst)
                CollectInstance(inst, at - eye, Quaternion.Identity, eye.ToFloat(), frustum, useFrustum);
        _single.Clear();
    }

    /// <summary>Adds a species or changes it, and grows its model anew. Everything scattered is looked up again unless <paramref name="invalidateScattered"/> is false (e.g. editor drafts).</summary>
    /// <param name="design">What to grow it from. Null: the design that the species names.</param>
    /// <param name="invalidateScattered">False for stage-only drafts that are never scattered on any planet.</param>
    /// <returns>What grew from <paramref name="design"/>.</returns>
    public GrownPlant? Define(FoliageSpeciesPrototype species, PlantDesignPrototype? design = null, bool invalidateScattered = true)
    {
        EnsureSpeciesLoaded();
        // Cells that are being scattered read the old tables.
        _speciesDict = new(_speciesDict, StringComparer.OrdinalIgnoreCase) { [species.ID] = species };
        if (!_speciesToIdx.TryGetValue(species.ID, out int index))
        {
            _speciesToIdx[species.ID] = index = _speciesArr.Length;
            Array.Resize(ref _speciesArr, index + 1);
            Array.Resize(ref _modelsArr, index + 1);
            Array.Resize(ref _lod0Lists, index + 1);
            Array.Resize(ref _lod0Bounds, index + 1);
            Array.Resize(ref _impLists, index + 1);
            Array.Resize(ref _impBounds, index + 1);
            (_lod0Lists[index], _lod0Bounds[index], _impLists[index], _impBounds[index]) = ([], [], [], []);
        }
        _speciesArr[index] = species;
        if ((_loader!.Forget(species.ID) ?? _modelsArr[index]) is { } old)
        {
            _pass.Release(old);
            _loader.Unload(old);
        }
        if (invalidateScattered) _planets.Clear();
        // Without a design it is made when something needs it.
        _modelsArr[index] = null;
        if (design == null) return null;
        (_modelsArr[index], var plant) = _loader.Grow(species, design, buildShadows: invalidateScattered);
        return plant;
    }

    /// <summary>Frees a stage-only species (such as the Plant Editor draft) so its GPU buffers, textures, and descriptor sets are not leaked when closing an editor.</summary>
    public void Undefine(string speciesId)
    {
        if (_loader == null || !_speciesToIdx.TryGetValue(speciesId, out int index)) return;
        if ((_loader.Forget(speciesId) ?? _modelsArr[index]) is { } old)
        {
            _pass.Release(old);
            _loader.Unload(old);
        }
        _modelsArr[index] = null;
    }

    /// <summary>Reloads custom leaf/petal parts from disk so newly added models appear immediately in the Plant Editor.</summary>
    public void ReloadPlantParts() => _loader?.ReloadParts();

    private void EnsureSpeciesLoaded()
    {
        if (_speciesArr.Length > 0 && _loader != null) return;
        _loader ??= new FoliageModelLoader(_meshes, _textures, id => Proto.TryIndex<PlantDesignPrototype>(id));
        var list = new List<FoliageSpeciesPrototype>();
        var dict = new Dictionary<string, FoliageSpeciesPrototype>(StringComparer.OrdinalIgnoreCase);
        var toIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var sp in Proto.EnumeratePrototypes<FoliageSpeciesPrototype>())
        {
            if (string.IsNullOrWhiteSpace(sp.ID) || dict.ContainsKey(sp.ID)) continue;
            toIdx[sp.ID] = list.Count;
            dict[sp.ID] = sp;
            list.Add(sp);
        }
        _speciesDict = dict;
        _speciesToIdx = toIdx;
        _speciesArr = list.ToArray();
        _modelsArr = new FoliageModelAsset?[_speciesArr.Length];
        _lod0Lists = new List<GpuFoliageInstance>[_speciesArr.Length];
        _lod0Bounds = new List<Vector4>[_speciesArr.Length];
        _impLists = new List<GpuFoliageInstance>[_speciesArr.Length];
        _impBounds = new List<Vector4>[_speciesArr.Length];
        for (int i = 0; i < _speciesArr.Length; i++)
        {
            _lod0Lists[i] = new List<GpuFoliageInstance>(64);
            _lod0Bounds[i] = new List<Vector4>(64);
            _impLists[i] = new List<GpuFoliageInstance>(512);
            _impBounds[i] = new List<Vector4>(512);
        }
    }

    private PlanetFoliageCache GetOrCreatePlanetCache(Entity planet, in PlanetComponent comp)
    {
        if (_planets.TryGetValue(planet, out var cache)) return cache;
        var biomes = new List<BiomePrototype>();
        if (comp.BiomeList != null)
        {
            for (int i = 0; i < comp.BiomeList.Count; i++)
            {
                string? id = comp.BiomeList[i].Id;
                if (!string.IsNullOrWhiteSpace(id) && Proto.TryIndex<BiomePrototype>(id) is { } b)
                    biomes.Add(b);
            }
        }
        cache = new PlanetFoliageCache { Biomes = biomes.ToArray() };
        _planets[planet] = cache;
        return cache;
    }

    private void EvictOldCells(PlanetFoliageCache cache)
    {
        var remove = new List<FoliageCellKey>();
        foreach (var (k, c) in cache.Cells)
            if (!c.Building && _frame - c.LastUsedFrame > 240)
                remove.Add(k);
        for (int i = 0; i < remove.Count; i++)
            cache.Cells.Remove(remove[i]);
    }

    public void Dispose()
    {
        _loader?.Dispose();
        _planets.Clear();
    }

    /// <summary>
    /// Visits nearby LOD0 planetary &amp; standalone plants with hierarchical wind bones for the skeletal foliage debug overlay.
    /// </summary>
    public void VisitNearbyPlantBones(
        in Vector3D<double> eye,
        double maxDist,
        Action<PlantWindBone[], Vector3D<double>, Quaternion, float, float, float, float> visitor)
    {
        double maxDistSq = maxDist * maxDist;
        float windTime = (float)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;
        // 1. Standalone / Plant Editor plants (snapshot preserved from Render phase into Overlay phase!)
        for (int i = 0; i < _lastSingle.Count; i++)
        {
            var s = _lastSingle[i];
            if (s.Species < 0 || s.Species >= _modelsArr.Length) continue;
            var model = _modelsArr[s.Species];
            if (model?.WindBones is not { Length: > 0 } bones) continue;
            if ((s.At - eye).LengthSquared > maxDistSq) continue;
            visitor(bones, s.At, s.Turn, s.Scale, model.Species.WindStrength, 1f, windTime);
        }
        // 2. Nearby planetary scattered trees/shrubs
        int visited = 0;
        foreach (var (planet, cache) in _planets)
        {
            if (!planet.IsAlive() || !planet.Has<TransformComponent>()) continue;
            var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());
            foreach (var cell in cache.NearbyMacro)
            {
                if (cell.Resolved is not { Length: > 0 } resolved) continue;
                for (int i = 0; i < resolved.Length; i++)
                {
                    ref readonly var inst = ref resolved[i];
                    if (inst.SpeciesIdx < 0 || inst.SpeciesIdx >= _modelsArr.Length) continue;
                    var model = _modelsArr[inst.SpeciesIdx];
                    if (model?.WindBones is not { Length: > 0 } bones) continue;
                    var wPos = frame.Out(inst.PlanetLocalPos);
                    if ((wPos - eye).LengthSquared > maxDistSq) continue;
                    var wRot = Quaternion.Normalize(frame.TurnFloat * inst.PlanetLocalRot);
                    visitor(bones, wPos, wRot, inst.Scale, model.Species.WindStrength, inst.Shelter, windTime);
                    if (++visited >= 48) return;
                }
            }
        }
    }
}

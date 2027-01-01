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
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Nature;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ground;

/// <summary>
/// Streams planetary trees, shrubs, grass, and boulders around the camera on background threads, classifies visible
/// instances into LOD0 3D vs auto-baked 8×8 hemi-octahedral impostors with complementary Bayer cross-fade, uploads
/// them to <see cref="FoliageRenderPass"/>, and submits nearby LOD0 trees/boulders into <see cref="SceneRayTracingManager.Foliage"/>.
/// </summary>
public sealed class FoliageRenderSystem : EntitySystem, IDisposable
{
    private const double MacroStreamRadius = 1550.0;
    private const double ClutterStreamRadius = 60.0;
    private const double ShadowCasterRadius = 62.0;
    private const int MaxShadowCasters = 128;
    private const int MaxConcurrentJobs = 6;
    private const int MaxCachedCells = 2400;

    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private VulkanTextureManager _textures = default!;
    [Dependency] private FoliageRenderPass _pass = default!;
    [Dependency] private SceneRayTracingManager _rays = default!;

    private static readonly QueryDescription PlanetsQuery = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();

    private sealed class CachedCell
    {
        public List<FoliageInstance>? Instances;
        public int ZoneFingerprint;
        public int OverrideVersion;
        public int LastUsedFrame;
        public bool Building;
    }

    private sealed class PlanetFoliageCache
    {
        public readonly Dictionary<FoliageCellKey, CachedCell> Cells = new();
        public BiomePrototype[] Biomes = Array.Empty<BiomePrototype>();
        public FoliageZoneSnapshot Zones = FoliageZoneSnapshot.Empty;
        public int LastZoneCheckFrame = -100;
    }

    private FoliageModelLoader? _loader;
    private Dictionary<string, FoliageSpeciesPrototype> _species = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Entity, PlanetFoliageCache> _planets = new();
    private readonly ConcurrentQueue<(Entity Planet, FoliageCellKey Key, List<FoliageInstance> Instances, int ZoneFp, int OverrideVer)> _completed = new();
    private int _inflightJobs;
    private int _frame;

    private readonly GpuFoliageInstance[] _staging = new GpuFoliageInstance[FoliageRenderPass.MaxInstancesPerFrame];
    private readonly Dictionary<string, List<GpuFoliageInstance>> _lod0BySpecies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<GpuFoliageInstance>> _impBySpecies = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FoliageRenderPass.Batch> _lod0Batches = new(16);
    private readonly List<FoliageRenderPass.Batch> _impBatches = new(16);
    private readonly List<(uint MeshId, Matrix4x4 Place, Vector3 Color, float DistSq)> _shadowCandidates = new(256);

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Runs right after GroundDrawSystem (-15) and before VulkanRenderSystem (0).</summary>
    public override int Order => -14;

    /// <summary>Can be toggled in tests or settings.</summary>
    public bool Enabled { get; set; } = true;

    public override void Update(float deltaTime)
    {
        _frame++;
        _rays.Foliage.Clear();

        if (!Enabled)
        {
            _pass.Stage(_staging, 0, Array.Empty<FoliageRenderPass.Batch>(), Array.Empty<FoliageRenderPass.Batch>());
            return;
        }

        EnsureSpeciesLoaded();
        if (_species.Count == 0)
        {
            _pass.Stage(_staging, 0, Array.Empty<FoliageRenderPass.Batch>(), Array.Empty<FoliageRenderPass.Batch>());
            return;
        }

        // Drain completed background cell scatters
        while (_completed.TryDequeue(out var done))
        {
            Interlocked.Decrement(ref _inflightJobs);
            if (_planets.TryGetValue(done.Planet, out var pCache) && pCache.Cells.TryGetValue(done.Key, out var cell))
            {
                cell.Instances = done.Instances;
                cell.ZoneFingerprint = done.ZoneFp;
                cell.OverrideVersion = done.OverrideVer;
                cell.Building = false;
            }
        }

        var eye = RenderFrameContext.Eye;
        int camSlot = RenderFrameContext.MapEditorView ? 0 : _spaces.SlotAt(eye);
        bool useFrustum = RenderFrameContext.ViewFromEye != Matrix4X4<double>.Identity;
        ViewBounds frustum = useFrustum ? new ViewBounds(RenderFrameContext.ViewProjectionFrom(eye)) : default;

        foreach (var list in _lod0BySpecies.Values) list.Clear();
        foreach (var list in _impBySpecies.Values) list.Clear();
        _shadowCandidates.Clear();

        Core.World.Query(in PlanetsQuery, (Entity planet, ref PlanetComponent comp, ref TransformComponent t) =>
        {
            int pSlot = _spaces.SlotOf(planet);
            if (!_ships.Between(pSlot, camSlot, out SpacePose planetToCam)) return;

            var ground = _ground.Soon(comp);
            if (ground == null) return;

            var frame = GroundSystem.FrameOf(t);
            var eyeInPlanet = frame.In(planetToCam.Back.Of(eye));
            double eyeAlt = eyeInPlanet.Length - ground.Radius;

            // Above orbital canopy cutoff (> 1,900 m over highest peak): terrain.frag Tier-3 canopy shading takes over cleanly!
            if (eyeAlt > ground.Highest + MacroStreamRadius + 350.0) return;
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

            // World-to-camera-space rotation for instances on this planet
            var planetWorldRot = Quaternion.Normalize(planetToCam.TurnFloat * frame.TurnFloat);

            // Stream & collect Tier 0 (Trees & Boulders) out to impostor range, and Tier 1 (Shrubs & Grass) close-up
            StreamAndCollectTier(planet, comp, ground, frame, planetToCam, planetWorldRot, eye, eyeInPlanet, horizon, frustum, useFrustum, cache, overrides, overrideVer, PlanetFoliage.TierMacro, MacroStreamRadius);
            if (eyeAlt < ground.Highest + ClutterStreamRadius + 40.0)
                StreamAndCollectTier(planet, comp, ground, frame, planetToCam, planetWorldRot, eye, eyeInPlanet, horizon, frustum, useFrustum, cache, overrides, overrideVer, PlanetFoliage.TierClutter, ClutterStreamRadius);

            // Periodic LRU eviction so cache stays bounded as the player flies around a planet
            if (cache.Cells.Count > MaxCachedCells && (_frame & 31) == 0)
                EvictOldCells(cache);
        });

        // Pack staged SSBO contiguous by species (LOD0 batches first, then Impostor batches)
        _lod0Batches.Clear();
        _impBatches.Clear();
        int cursor = 0;

        foreach (var (speciesId, list) in _lod0BySpecies)
        {
            if (list.Count == 0 || cursor >= FoliageRenderPass.MaxInstancesPerFrame) continue;
            if (!_species.TryGetValue(speciesId, out var sp)) continue;
            var model = _loader!.GetOrLoad(sp);
            if (model == null) continue;

            int take = Math.Min(list.Count, FoliageRenderPass.MaxInstancesPerFrame - cursor);
            for (int i = 0; i < take; i++) _staging[cursor + i] = list[i];
            _lod0Batches.Add(new FoliageRenderPass.Batch(model, cursor, take));
            cursor += take;
        }

        foreach (var (speciesId, list) in _impBySpecies)
        {
            if (list.Count == 0 || cursor >= FoliageRenderPass.MaxInstancesPerFrame) continue;
            if (!_species.TryGetValue(speciesId, out var sp)) continue;
            var model = _loader!.GetOrLoad(sp);
            if (model == null || model.ImpostorAlbedoTexId == 0) continue;

            int take = Math.Min(list.Count, FoliageRenderPass.MaxInstancesPerFrame - cursor);
            for (int i = 0; i < take; i++) _staging[cursor + i] = list[i];
            _impBatches.Add(new FoliageRenderPass.Batch(model, cursor, take));
            cursor += take;
        }

        _pass.Stage(_staging, cursor, _lod0Batches, _impBatches);

        // Submit nearest shadow-casting LOD0 trees/boulders into SceneRayTracingManager.Foliage for hardware RT shadows
        if (_shadowCandidates.Count > 0)
        {
            if (_shadowCandidates.Count > MaxShadowCasters)
                _shadowCandidates.Sort(static (a, b) => a.DistSq.CompareTo(b.DistSq));
            int n = Math.Min(_shadowCandidates.Count, MaxShadowCasters);
            for (int i = 0; i < n; i++)
            {
                var c = _shadowCandidates[i];
                _rays.Foliage.Add((c.MeshId, c.Place, c.Color));
            }
        }
    }

    private void StreamAndCollectTier(
        Entity planet,
        in PlanetComponent comp,
        PlanetGround ground,
        in PlanetFrame frame,
        in SpacePose planetToCam,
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
        var eyeDir = eyeInPlanet / eyeInPlanet.Length;
        var (side, fx, fy) = CubeSphere.Place(eyeDir);

        double cx = (fx + 1.0) * 0.5 * cellsPerSide;
        double cy = (fy + 1.0) * 0.5 * cellsPerSide;
        int cellRadius = Math.Clamp((int)Math.Ceiling(streamRadius / Math.Max(cellWidth, 1.0)), 1, tier == PlanetFoliage.TierMacro ? 26 : 5);
        var horizonLimit = new GroundHorizon.Limit(horizon, cellWidth);
        double maxStreamSq = (streamRadius + cellWidth) * (streamRadius + cellWidth);

        int seed = comp.Seed;
        float relief = comp.MaxElevationInMeters;
        float seaLevel = comp.WaterLevelRatio;
        var zones = cache.Zones;
        int zoneFp = zones.Fingerprint;

        for (int dy = -cellRadius; dy <= cellRadius; dy++)
        {
            for (int dx = -cellRadius; dx <= cellRadius; dx++)
            {
                int ix = (int)Math.Floor(cx) + dx;
                int iy = (int)Math.Floor(cy) + dy;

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
                var cellSphereCenter = PlanetFoliage.CellCenterOnSphere(ground, key);
                if (horizon.Hides(cellSphereCenter, horizonLimit)) continue;

                // Quick distance reject before touching dictionaries
                if ((cellSphereCenter - eyeInPlanet).LengthSquared > maxStreamSq + (ground.Highest + 100.0) * (ground.Highest + 100.0))
                    continue;

                if (!cache.Cells.TryGetValue(key, out var cell))
                    cache.Cells[key] = cell = new CachedCell();

                cell.LastUsedFrame = _frame;

                bool stale = cell.Instances == null || cell.ZoneFingerprint != zoneFp || cell.OverrideVersion != overrideVer;
                if (stale && !cell.Building && Volatile.Read(ref _inflightJobs) < MaxConcurrentJobs)
                {
                    cell.Building = true;
                    Interlocked.Increment(ref _inflightJobs);
                    var biomes = cache.Biomes;
                    var spDict = _species;
                    Task.Run(() =>
                    {
                        var scattered = PlanetFoliage.ScatterCell(ground, seed, relief, seaLevel, biomes, spDict, key, zones, overrides);
                        _completed.Enqueue((planet, key, scattered, zoneFp, overrideVer));
                    });
                }

                var instances = cell.Instances;
                if (instances == null || instances.Count == 0) continue;

                // Cell-level frustum cull
                if (useFrustum)
                {
                    var worldCellPos = planetToCam.Of(frame.Out(cellSphereCenter));
                    float cullR = (float)(cellWidth * 0.9 + Math.Max(35.0, relief * 0.25));
                    if (!frustum.Shows((worldCellPos - eyeWorld).ToFloat(), cullR)) continue;
                }

                // Emit visible instances into LOD0 and/or Impostor lists
                for (int i = 0; i < instances.Count; i++)
                {
                    var inst = instances[i];
                    if (!_species.TryGetValue(inst.SpeciesId, out var sp)) continue;
                    var model = _loader!.GetOrLoad(sp);
                    if (model == null) continue;

                    var worldPos = planetToCam.Of(frame.Out(inst.PlanetLocalPos));
                    var rel = (worldPos - eyeWorld).ToFloat();
                    float distSq = rel.LengthSquared();
                    float maxDist = sp.ImpostorDistance > 0f ? sp.ImpostorDistance : sp.Lod0Distance;
                    if (distSq > maxDist * maxDist) continue;

                    float dist = MathF.Sqrt(distSq);
                    float cullRadius = model.BoundsRadius * inst.Scale;
                    var worldRot = Quaternion.Normalize(planetWorldRot * inst.PlanetLocalRot);
                    Vector3 centerRel = rel + Vector3.Transform(model.BoundsCenter * inst.Scale, worldRot);

                    if (useFrustum && !frustum.Shows(centerRel, cullRadius + 1.5f)) continue;

                    float lod0 = sp.Lod0Distance;
                    float fadeBand = MathF.Max(2f, sp.CrossFadeMeters);
                    bool hasImpostor = sp.ImpostorDistance > lod0 && model.ImpostorAlbedoTexId != 0;

                    // Tier 1 (LOD0 full 3D mesh)
                    if (dist < lod0 + fadeBand * 0.5f)
                    {
                        float fade = 1f;
                        if (dist > lod0 - fadeBand * 0.5f)
                            fade = Math.Clamp((lod0 + fadeBand * 0.5f - dist) / fadeBand, 0f, 1f);

                        if (fade > 0.01f)
                        {
                            if (!_lod0BySpecies.TryGetValue(sp.ID, out var lodList))
                                _lod0BySpecies[sp.ID] = lodList = new List<GpuFoliageInstance>(64);

                            lodList.Add(new GpuFoliageInstance
                            {
                                PosScale = new Vector4(rel, inst.Scale),
                                Rotation = new Vector4(worldRot.X, worldRot.Y, worldRot.Z, worldRot.W),
                                TintPhase = new Vector4(inst.Tint.X, inst.Tint.Y, inst.Tint.Z, inst.WindPhase),
                                FadeParams = new Vector4(fade, 0f, dist, 0f) // polarity 0 = fade out as dist increases
                            });

                            if (sp.CastShadows && model.ShadowMeshId != 0 && dist < ShadowCasterRadius)
                            {
                                var mWorld = Matrix4x4.CreateScale(inst.Scale)
                                           * Matrix4x4.CreateFromQuaternion(worldRot)
                                           * Matrix4x4.CreateTranslation(worldPos.ToFloat());
                                _shadowCandidates.Add((model.ShadowMeshId, mWorld, model.ShadowColor * new Vector3(inst.Tint.X, inst.Tint.Y, inst.Tint.Z), distSq));
                            }
                        }
                    }

                    // Tier 2 (Auto-baked 8×8 hemi-octahedral impostor from mid-close to horizon)
                    if (hasImpostor && dist > lod0 - fadeBand * 0.5f)
                    {
                        float fadeIn = dist < lod0 + fadeBand * 0.5f
                            ? Math.Clamp((dist - (lod0 - fadeBand * 0.5f)) / fadeBand, 0f, 1f)
                            : 1f;
                        float farFadeSpan = MathF.Min(160f, sp.ImpostorDistance * 0.14f);
                        float fadeOut = dist > sp.ImpostorDistance - farFadeSpan
                            ? Math.Clamp((sp.ImpostorDistance - dist) / MathF.Max(1f, farFadeSpan), 0f, 1f)
                            : 1f;
                        float fade = MathF.Min(fadeIn, fadeOut);

                        if (fade > 0.01f)
                        {
                            if (!_impBySpecies.TryGetValue(sp.ID, out var impList))
                                _impBySpecies[sp.ID] = impList = new List<GpuFoliageInstance>(256);

                            impList.Add(new GpuFoliageInstance
                            {
                                PosScale = new Vector4(centerRel, cullRadius),
                                Rotation = new Vector4(worldRot.X, worldRot.Y, worldRot.Z, worldRot.W),
                                TintPhase = new Vector4(inst.Tint.X, inst.Tint.Y, inst.Tint.Z, inst.WindPhase),
                                FadeParams = new Vector4(fade, 1f, dist, 0f) // polarity 1 = complementary Bayer cross-fade with LOD0!
                            });
                        }
                    }
                }
            }
        }
    }

    private void EnsureSpeciesLoaded()
    {
        if (_species.Count > 0 && _loader != null) return;
        _loader ??= new FoliageModelLoader(_meshes, _textures);
        var dict = new Dictionary<string, FoliageSpeciesPrototype>(StringComparer.OrdinalIgnoreCase);
        foreach (var sp in Proto.EnumeratePrototypes<FoliageSpeciesPrototype>())
            if (!string.IsNullOrWhiteSpace(sp.ID)) dict[sp.ID] = sp;
        _species = dict;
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
}

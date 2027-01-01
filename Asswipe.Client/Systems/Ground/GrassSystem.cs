using System.Collections.Concurrent;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ground;

/// <summary>
/// Maintains a smooth camera-anchored 128×128 curved-planet height + biome/FoliageZone snapshot on a background thread
/// and feeds camera frustum planes + world-snapped grid coordinates into <see cref="GrassPass"/> for GPU Compute +
/// Indirect opaque 3D Bezier grass rendering.
/// </summary>
public sealed class GrassSystem : EntitySystem
{
    private const float NearSpacing = 0.095f;
    private const uint NearGrid = 448u; // ~42.5 m box covering 0..21 m radius
    private const float MidSpacing = 0.21f;
    private const uint MidGrid = 496u;  // ~104 m box covering 18.5..52 m radius
    private const double ReanchorDistance = 14.0;

    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private GrassPass _pass = default!;

    private sealed record SnapshotResult(
        Entity Planet,
        Vector3D<double> AnchorInPlanet,
        Vector3 TanU,
        Vector3 TanV,
        Vector3 Up,
        int ZoneFingerprint,
        Vector4[] Heights,
        byte[] Biomes);

    private readonly ConcurrentQueue<SnapshotResult> _ready = new();
    private SnapshotResult? _active;
    private bool _building;
    private int _frame;
    private int _lastZoneCheckFrame = -100;
    private FoliageZoneSnapshot _cachedZones = FoliageZoneSnapshot.Empty;

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Runs right after SurfaceInteractionSystem (-16) and before VulkanRenderSystem (0).</summary>
    public override int Order => -15;

    public bool Enabled { get; set; } = true;

    public override void Update(float deltaTime)
    {
        _frame++;
        if (!Enabled) { _pass.StageEmpty(); return; }

        while (_ready.TryDequeue(out var done))
        {
            _building = false;
            _active = done;
            _pass.QueueSnapshotUpload(done.Heights, done.Biomes);
        }

        var eye = RenderFrameContext.Eye;
        int camSlot = RenderFrameContext.MapEditorView ? 0 : _spaces.SlotAt(eye);
        if (_ground.Nearest(eye, out var frame) is var planet && planet == Entity.Null)
        {
            _pass.StageEmpty();
            return;
        }
        if (_spaces.SlotOf(planet) != camSlot)
        {
            _pass.StageEmpty();
            return;
        }

        var settings = planet.Get<PlanetComponent>();
        var ground = _ground.Soon(settings);
        if (ground == null)
        {
            _pass.StageEmpty();
            return;
        }

        var eyeInPlanet = frame.In(eye);
        if (eyeInPlanet.Length < 1.0) { _pass.StageEmpty(); return; }
        double alt = eyeInPlanet.Length - ground.Radius;
        if (alt > ground.Highest + 85.0)
        {
            _pass.StageEmpty();
            return;
        }

        if (_frame - _lastZoneCheckFrame >= 15)
        {
            _cachedZones = _ground.BuildFoliageZones(planet, frame);
            _lastZoneCheckFrame = _frame;
        }

        var eyeDir = eyeInPlanet / eyeInPlanet.Length;
        var surfUnderEye = eyeDir * (ground.Radius + ground.HeightOf(eyeDir));

        bool needSnapshot = _active == null
                         || _active.Planet != planet
                         || _active.ZoneFingerprint != _cachedZones.Fingerprint
                         || (surfUnderEye - _active.AnchorInPlanet).Length > ReanchorDistance;

        if (needSnapshot && !_building)
        {
            _building = true;
            var biomes = settings.BiomeList.Select(id => Proto.TryIndex<BiomePrototype>(id.Id!)).Where(b => b != null).Cast<BiomePrototype>().ToArray();
            var zones = _cachedZones;
            float relief = settings.MaxElevationInMeters;
            float seaLevel = settings.WaterLevelRatio;
            var anchor = surfUnderEye;
            var up = eyeDir.ToFloat();

            // Stable tangent basis from planet axes so re-anchoring preserves world-aligned grid smoothly
            Vector3 refAxis = MathF.Abs(up.Y) < 0.92f ? Vector3.UnitY : Vector3.UnitX;
            Vector3 tanU = Vector3.Normalize(Vector3.Cross(refAxis, up));
            Vector3 tanV = Vector3.Cross(up, tanU);

            Task.Run(() =>
            {
                var res = BuildSnapshot(planet, ground, relief, seaLevel, biomes, zones, anchor, tanU, tanV, up);
                _ready.Enqueue(res);
            });
        }

        if (_active == null || _active.Planet != planet)
        {
            _pass.StageEmpty();
            return;
        }

        // Compute camera offset in the active patch tangent plane for world-snapped grid origins (zero grass swimming!)
        var anchorWorld = frame.Out(_active.AnchorInPlanet);
        var anchorRelCam = (anchorWorld - eye).ToFloat();
        var eyeRelAnchor = (eyeInPlanet - _active.AnchorInPlanet).ToFloat();
        float camU = Vector3.Dot(eyeRelAnchor, _active.TanU);
        float camV = Vector3.Dot(eyeRelAnchor, _active.TanV);

        // Extract 6 frustum planes from camera-relative ViewProjection matrix
        var vp = RenderFrameContext.ViewFromEye.ToFloat();
        Span<Vector4> planes = stackalloc Vector4[6];
        ExtractFrustumPlanes(vp, planes);

        var q = frame.TurnFloat;
        uint interactTiles = SurfaceInteractionPass.TilesPerSideFor(ground);
        uint planetHash = SurfaceInteractionPass.PlanetHashOf(settings.Seed);
        Vector4 p0 = planes[0], p1 = planes[1], p2 = planes[2], p3 = planes[3], p4 = planes[4], p5 = planes[5];

        GrassPass.GrassCullUbo MakeUbo(uint ringMode, float spacing, uint gridN, float innerR, float outerR, uint maxInst, uint baseOffset)
        {
            float halfSpan = gridN * 0.5f;
            float snapX = MathF.Floor(camU / spacing - halfSpan);
            float snapY = MathF.Floor(camV / spacing - halfSpan);
            return new GrassPass.GrassCullUbo
            {
                Frustum0 = p0,
                Frustum1 = p1,
                Frustum2 = p2,
                Frustum3 = p3,
                Frustum4 = p4,
                Frustum5 = p5,
                PatchAnchorRelCam = new Vector4(anchorRelCam, GrassPass.PatchSizeMeters),
                PatchOriginInPlanet = new Vector4(_active.AnchorInPlanet.ToFloat(), settings.Radius),
                PatchTanU = new Vector4(_active.TanU, ringMode),
                PatchTanV = new Vector4(_active.TanV, spacing),
                PatchUp = new Vector4(_active.Up, gridN),
                PlanetToWorldQuat = new Vector4(q.X, q.Y, q.Z, q.W),
                GridSnappedOrigin = new Vector4(snapX, snapY, innerR, outerR),
                InteractTilesPerSide = interactTiles,
                PlanetSeedHash = planetHash,
                MaxInstances = maxInst,
                BaseInstanceOffset = baseOffset
            };
        }

        var nearUbo = MakeUbo(0u, NearSpacing, NearGrid, 0f, 21f, (uint)GrassPass.MaxNearBlades, 0u);
        var midUbo  = MakeUbo(1u, MidSpacing,  MidGrid, 18.5f, 52f, (uint)GrassPass.MaxMidBlades, (uint)GrassPass.MaxNearBlades);
        _pass.StageFrame(nearUbo, NearGrid, midUbo, MidGrid);
    }

    private static SnapshotResult BuildSnapshot(
        Entity planet,
        PlanetGround ground,
        float relief,
        float seaLevelRatio,
        BiomePrototype[] biomes,
        FoliageZoneSnapshot zones,
        Vector3D<double> anchor,
        Vector3 tanU,
        Vector3 tanV,
        Vector3 up)
    {
        const int N = GrassPass.SnapshotSize;
        float size = GrassPass.PatchSizeMeters;
        double seaLevelMeters = seaLevelRatio * relief;
        double normalEps = 0.85 / ground.Radius;

        var heights = new Vector4[N * N];
        var biomeBytes = new byte[N * N * 4];
        bool anyZones = zones.AnyOverlapsSphere(anchor, size * 0.85 + 30.0);

        for (int y = 0; y < N; y++)
        {
            float vM = ((y + 0.5f) / N - 0.5f) * size;
            for (int x = 0; x < N; x++)
            {
                float uM = ((x + 0.5f) / N - 0.5f) * size;
                var approx = anchor + (tanU * uM + tanV * vM).ToDouble();
                var dir = Vector3D.Normalize(approx);
                var gp = ground.At(dir);
                var surfPos = dir * (ground.Radius + gp.Height);

                // Slope dot product from 2 orthogonal tangent probes
                double hA = ground.HeightOf(Vector3D.Normalize(dir + tanU.ToDouble() * normalEps));
                double hB = ground.HeightOf(Vector3D.Normalize(dir + tanV.ToDouble() * normalEps));
                float stepM = (float)(normalEps * ground.Radius);
                Vector3 pUp = dir.ToFloat();
                Vector3 sNorm = Vector3.Normalize(pUp * stepM - tanU * (float)(hA - gp.Height) - tanV * (float)(hB - gp.Height));
                float slopeDot = Vector3.Dot(sNorm, pUp);

                int idx = y * N + x;
                heights[idx] = new Vector4((surfPos - anchor).ToFloat(), slopeDot);

                // Evaluate biome grass density, height, dryness, and FoliageZone / LevelStamp clearings!
                float density = 0f, heightScale = 0.6f, dryness = 0f;
                float altAboveSea = gp.Height - (float)seaLevelMeters;
                if (altAboveSea > 0.65f && slopeDot > 0.76f && biomes.Length > 0)
                {
                    var biome = NearestBiome(gp, biomes);
                    switch (biome.Ground)
                    {
                        case GroundLayer.Grass:
                            bool isWarmDry = biome.Temperature > 70f || biome.Precipitation < 0.35f;
                            density = isWarmDry ? 0.68f : 0.96f;
                            heightScale = isWarmDry ? 0.78f : 0.85f;
                            dryness = biome.Temperature > 70f ? 0.78f : (biome.Precipitation < 0.35f ? 0.55f : 0.08f);
                            break;
                        case GroundLayer.LeafLitter:
                            density = 0.42f;
                            heightScale = 0.55f;
                            dryness = 0.14f;
                            break;
                        case GroundLayer.Soil:
                            density = 0.35f;
                            heightScale = 0.48f;
                            dryness = 0.48f;
                            break;
                        default:
                            density = 0f;
                            break;
                    }

                    // Smooth altitude alpine grassline fade
                    density *= 1f - Math.Clamp((altAboveSea - 420f) / 140f, 0f, 1f);
                    // Natural slope thinning near rocky cliffs
                    density *= Math.Clamp((slopeDot - 0.76f) / 0.12f, 0f, 1f);

                    // Respect authorable FoliageZones AND automatic LevelStamp building clearings!
                    if (anyZones && density > 0f)
                    {
                        var eval = zones.Evaluate(surfPos, "MeadowGrass");
                        density = Math.Clamp(density * eval.DensityMultiplier, 0f, 1f);
                        heightScale = Math.Clamp(heightScale * eval.ScaleMultiplier, 0.2f, 1f);
                    }
                }

                biomeBytes[idx * 4 + 0] = (byte)Math.Clamp((int)(density * 255f + 0.5f), 0, 255);
                biomeBytes[idx * 4 + 1] = (byte)Math.Clamp((int)(heightScale * 255f + 0.5f), 0, 255);
                biomeBytes[idx * 4 + 2] = (byte)Math.Clamp((int)(dryness * 255f + 0.5f), 0, 255);
                biomeBytes[idx * 4 + 3] = 255;
            }
        }

        return new SnapshotResult(planet, anchor, tanU, tanV, up, zones.Fingerprint, heights, biomeBytes);
    }

    private static BiomePrototype NearestBiome(in GroundPoint point, BiomePrototype[] biomes)
    {
        const float Degrees = 150f;
        BiomePrototype best = biomes[0];
        float bestDist = float.MaxValue;
        for (int i = 0; i < biomes.Length; i++)
        {
            var b = biomes[i];
            float tNorm = Math.Clamp((b.Temperature + Degrees) / (2f * Degrees), 0f, 1f);
            float dr = point.Rain - b.Precipitation;
            float dt = point.Warmth - tNorm;
            float d2 = dr * dr + dt * dt;
            if (d2 < bestDist) { bestDist = d2; best = b; }
        }
        return best;
    }

    private static void ExtractFrustumPlanes(in Matrix4x4 m, Span<Vector4> p)
    {
        // Row-vector clip space (v * M): x in [-w,w], y in [-w,w], z in [0,w] (Vulkan reversed-Z)
        p[0] = NormalizePlane(new Vector4(m.M14 + m.M11, m.M24 + m.M21, m.M34 + m.M31, m.M44 + m.M41)); // Left
        p[1] = NormalizePlane(new Vector4(m.M14 - m.M11, m.M24 - m.M21, m.M34 - m.M31, m.M44 - m.M41)); // Right
        p[2] = NormalizePlane(new Vector4(m.M14 + m.M12, m.M24 + m.M22, m.M34 + m.M32, m.M44 + m.M42)); // Bottom
        p[3] = NormalizePlane(new Vector4(m.M14 - m.M12, m.M24 - m.M22, m.M34 - m.M32, m.M44 - m.M42)); // Top
        p[4] = NormalizePlane(new Vector4(m.M13,         m.M23,         m.M33,         m.M43));         // Far (z >= 0)
        p[5] = NormalizePlane(new Vector4(m.M14 - m.M13, m.M24 - m.M23, m.M34 - m.M33, m.M44 - m.M43)); // Near (z <= w)
    }

    private static Vector4 NormalizePlane(Vector4 pl)
    {
        float l = MathF.Sqrt(pl.X * pl.X + pl.Y * pl.Y + pl.Z * pl.Z);
        return l > 1e-6f ? pl / l : pl;
    }
}

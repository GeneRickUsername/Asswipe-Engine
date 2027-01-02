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
using Asswipe.Shared.Prototypes.Nature;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ground;

/// <summary>
/// Maintains a dual-cascade camera-anchored curved-planet height + biome/FoliageZone snapshot (Near 64 m + Far 420 m)
/// on a background thread and computes tight frustum-wedge world-snapped dispatch rectangles for all 3 grass LOD rings
/// (Near 0–20 m, Mid 16–68 m, Far 60–195 m) in <see cref="GrassPass"/>.
/// </summary>
public sealed class GrassSystem : EntitySystem
{
    private const float NearSpacing = 0.048f; // ~434 blades/m^2 ultra-dense clumped meadow clods
    private const float MidSpacing  = 0.160f; // graduated mid carpet with dynamic width compensation (zero cap truncation)
    private const float FarSpacing  = 0.480f; // wide 3-vert horizon ocean out to 195 m (zero cap truncation)
    private const float AnchorQuantum = 3.84f; // exact multiple: 80*NearSpacing = 24*MidSpacing = 8*FarSpacing -> zero re-anchor pop!
    private const double ReanchorDistance = 12.0;

    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private GrassPass _pass = default!;
    [Dependency] private SurfaceInteractionPass _interaction = default!;

    private sealed record SnapshotResult(
        Entity Planet,
        Vector3D<double> AnchorInPlanet,
        Vector3 TanU,
        Vector3 TanV,
        Vector3 Up,
        int OriginStepsU,
        int OriginStepsV,
        int ZoneFingerprint,
        int GradeVersion,
        Vector4[] NearHeights,
        byte[] NearBiomes,
        Vector4[] FarHeights,
        byte[] FarBiomes,
        GrassPass.GpuGrassMaskZone[] MaskZones,
        int MaskZoneCount,
        uint[] MaskGrid);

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
        // Automatically hide 3D grass when F9 ground debug visualizer is active so the 2D map is unobstructed
        if (!Enabled || _interaction.DebugVisualizeMode != 0u)
        {
            _pass.StageEmpty();
            return;
        }

        while (_ready.TryDequeue(out var done))
        {
            _building = false;
            _active = done;
            _pass.QueueSnapshotUpload(done.NearHeights, done.NearBiomes, done.FarHeights, done.FarBiomes, done.MaskZones, done.MaskZoneCount, done.MaskGrid);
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
        if (alt > ground.Highest + 185.0)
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

        int gradeVer = ground.GradeVersion;
        bool needSnapshot = _active == null
                         || _active.Planet != planet
                         || _active.ZoneFingerprint != _cachedZones.Fingerprint
                         || _active.GradeVersion != gradeVer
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
            int originStepsU = 0, originStepsV = 0;
            Vector3 tanU, tanV;

            if (_active != null && _active.Planet == planet && (surfUnderEye - _active.AnchorInPlanet).Length < 90.0)
            {
                // Snap re-anchor steps to integer multiples of AnchorQuantum (4.16 m) along continuous parallel-transported
                // tangent axes so every grass blade keeps its EXACT world position & hash seed as you walk (zero flicker/pop!).
                var delta = (surfUnderEye - _active.AnchorInPlanet).ToFloat();
                int stepU = (int)MathF.Round(Vector3.Dot(delta, _active.TanU) / AnchorQuantum);
                int stepV = (int)MathF.Round(Vector3.Dot(delta, _active.TanV) / AnchorQuantum);
                originStepsU = _active.OriginStepsU + stepU;
                originStepsV = _active.OriginStepsV + stepV;

                var stepped = _active.AnchorInPlanet + (_active.TanU * (stepU * AnchorQuantum) + _active.TanV * (stepV * AnchorQuantum)).ToDouble();
                var steppedDir = Vector3D.Normalize(stepped);
                anchor = steppedDir * (ground.Radius + ground.HeightOf(steppedDir));
                up = steppedDir.ToFloat();
                tanU = Vector3.Normalize(_active.TanU - up * Vector3.Dot(_active.TanU, up));
                tanV = Vector3.Normalize(Vector3.Cross(up, tanU));
            }
            else
            {
                Vector3 refAxis = MathF.Abs(up.Y) < 0.92f ? Vector3.UnitY : Vector3.UnitX;
                tanU = Vector3.Normalize(Vector3.Cross(refAxis, up));
                tanV = Vector3.Cross(up, tanU);
            }

            Task.Run(() =>
            {
                int builtGradeVer = ground.GradeVersion;
                BuildCascade(ground, relief, seaLevel, biomes, anchor, tanU, tanV, GrassPass.NearPatchSizeMeters, out var nh, out var nb);
                BuildCascade(ground, relief, seaLevel, biomes, anchor, tanU, tanV, GrassPass.FarPatchSizeMeters,  out var fh, out var fb);
                var masks = PackGrassMaskZones(zones, anchor, GrassPass.FarPatchSizeMeters * 0.65 + 45.0, out int maskCount);
                var maskGrid = BuildMaskGrid(masks, maskCount, tanU, tanV);
                _ready.Enqueue(new SnapshotResult(planet, anchor, tanU, tanV, up, originStepsU, originStepsV, zones.Fingerprint, builtGradeVer, nh, nb, fh, fb, masks, maskCount, maskGrid));
            });
        }

        if (_active == null || _active.Planet != planet)
        {
            _pass.StageEmpty();
            return;
        }

        var anchorWorld = frame.Out(_active.AnchorInPlanet);
        var anchorRelCam = (anchorWorld - eye).ToFloat();
        var eyeRelAnchor = (eyeInPlanet - _active.AnchorInPlanet).ToFloat();
        float camU = Vector3.Dot(eyeRelAnchor, _active.TanU);
        float camV = Vector3.Dot(eyeRelAnchor, _active.TanV);

        // Project camera forward into patch tangent plane for tight frustum-wedge dispatch bounds (skips ~70% behind camera!)
        var q = frame.TurnFloat;
        var camFwdPlanet = Vector3.Transform(RenderFrameContext.CameraForward, Quaternion.Inverse(q));
        float fu = Vector3.Dot(camFwdPlanet, _active.TanU);
        float fv = Vector3.Dot(camFwdPlanet, _active.TanV);
        float horizLen = MathF.Sqrt(fu * fu + fv * fv);

        var vp = RenderFrameContext.ViewFromEye.ToFloat();
        Span<Vector4> planes = stackalloc Vector4[6];
        ExtractFrustumPlanes(vp, planes);
        Vector4 p0 = planes[0], p1 = planes[1], p2 = planes[2], p3 = planes[3], p4 = planes[4], p5 = planes[5];

        uint interactTiles = SurfaceInteractionPass.TilesPerSideFor(ground);
        uint planetHash = SurfaceInteractionPass.PlanetHashOf(settings.Seed);
        var anchorInPlanetF = _active.AnchorInPlanet.ToFloat();
        var activeTanU = _active.TanU;
        var activeTanV = _active.TanV;
        var activeUp = _active.Up;
        int activeStepsU = _active.OriginStepsU;
        int activeStepsV = _active.OriginStepsV;

        (GrassPass.GrassCullUbo ubo, uint gx, uint gy) MakeRing(
            uint ringMode, float spacing, float patchSize, float innerR, float outerR, uint maxInst, uint baseOffset)
        {
            float halfPatch = patchSize * 0.49f;
            float minU, maxU, minV, maxV;

            if (horizLen < 0.25f)
            {
                // Looking nearly straight down/up: dispatch symmetric circle around camera
                minU = camU - outerR; maxU = camU + outerR;
                minV = camV - outerR; maxV = camV + outerR;
            }
            else
            {
                float dfu = fu / horizLen, dfv = fv / horizLen;
                float ru = -dfv, rv = dfu;
                float backPad = MathF.Min(outerR, 4.5f);
                float sideHalf = outerR * 1.42f; // generous >108 deg cone margin

                float u0 = camU - dfu * backPad - ru * backPad;
                float v0 = camV - dfv * backPad - rv * backPad;
                float u1 = camU - dfu * backPad + ru * backPad;
                float v1 = camV - dfv * backPad + rv * backPad;
                float u2 = camU + dfu * outerR - ru * sideHalf;
                float v2 = camV + dfv * outerR - rv * sideHalf;
                float u3 = camU + dfu * outerR + ru * sideHalf;
                float v3 = camV + dfv * outerR + rv * sideHalf;

                minU = MathF.Max(camU - outerR, MathF.Min(MathF.Min(u0, u1), MathF.Min(u2, u3)));
                maxU = MathF.Min(camU + outerR, MathF.Max(MathF.Max(u0, u1), MathF.Max(u2, u3)));
                minV = MathF.Max(camV - outerR, MathF.Min(MathF.Min(v0, v1), MathF.Min(v2, v3)));
                maxV = MathF.Min(camV + outerR, MathF.Max(MathF.Max(v0, v1), MathF.Max(v2, v3)));
            }

            minU = Math.Clamp(minU, -halfPatch, halfPatch);
            maxU = Math.Clamp(maxU, -halfPatch, halfPatch);
            minV = Math.Clamp(minV, -halfPatch, halfPatch);
            maxV = Math.Clamp(maxV, -halfPatch, halfPatch);

            float snapX = MathF.Floor(minU / spacing);
            float snapY = MathF.Floor(minV / spacing);
            uint gx = maxU > minU ? (uint)Math.Clamp((int)(MathF.Ceiling(maxU / spacing) - snapX) + 1, 0, 1024) : 0u;
            uint gy = maxV > minV ? (uint)Math.Clamp((int)(MathF.Ceiling(maxV / spacing) - snapY) + 1, 0, 1024) : 0u;

            var ubo = new GrassPass.GrassCullUbo
            {
                Frustum0 = p0,
                Frustum1 = p1,
                Frustum2 = p2,
                Frustum3 = p3,
                Frustum4 = p4,
                Frustum5 = p5,
                PatchAnchorRelCam = new Vector4(anchorRelCam, patchSize),
                PatchOriginInPlanet = new Vector4(anchorInPlanetF, settings.Radius),
                PatchTanU = new Vector4(activeTanU, ringMode),
                PatchTanV = new Vector4(activeTanV, spacing),
                PatchUp = new Vector4(activeUp, gx),
                PlanetToWorldQuat = new Vector4(q.X, q.Y, q.Z, q.W),
                GridSnappedOrigin = new Vector4(snapX, snapY, innerR, outerR),
                InteractTilesPerSide = interactTiles,
                PlanetSeedHash = planetHash,
                MaxInstances = maxInst,
                BaseInstanceOffset = baseOffset,
                GridCountX = gx,
                GridCountY = gy,
                HashOffsetX = activeStepsU * (int)MathF.Round(AnchorQuantum / spacing),
                HashOffsetY = activeStepsV * (int)MathF.Round(AnchorQuantum / spacing),
                MaskZoneCount = (uint)_active.MaskZoneCount
            };
            return (ubo, gx, gy);
        }

        var (nearUbo, nGx, nGy) = MakeRing(0u, NearSpacing, GrassPass.NearPatchSizeMeters, 0f,    20f,  (uint)GrassPass.MaxNearBlades, 0u);
        var (midUbo,  mGx, mGy) = MakeRing(1u, MidSpacing,  GrassPass.FarPatchSizeMeters,  16f,   68f,  (uint)GrassPass.MaxMidBlades,  (uint)GrassPass.MaxNearBlades);
        var (farUbo,  fGx, fGy) = MakeRing(2u, FarSpacing,  GrassPass.FarPatchSizeMeters,  60f,   195f, (uint)GrassPass.MaxFarBlades,  (uint)(GrassPass.MaxNearBlades + GrassPass.MaxMidBlades));
        _pass.StageFrame(nearUbo, nGx, nGy, midUbo, mGx, mGy, farUbo, fGx, fGy);
    }

    private static GrassPass.GpuGrassMaskZone[] PackGrassMaskZones(FoliageZoneSnapshot zones, in Vector3D<double> anchor, double patchRadius, out int count)
    {
        count = 0;
        var entries = zones.Entries;
        if (entries.Length == 0) return Array.Empty<GrassPass.GpuGrassMaskZone>();

        var packed = new GrassPass.GpuGrassMaskZone[Math.Min(entries.Length, GrassPass.MaxMaskZones)];
        for (int i = 0; i < entries.Length && count < packed.Length; i++)
        {
            ref readonly var z = ref entries[i];
            bool affectsGrass = z.Excludes("MeadowGrass", FoliageCategory.Grass)
                || z.Promotes("MeadowGrass", FoliageCategory.Grass)
                || ((z.PromoteSpecies == null || z.PromoteSpecies.Length == 0) && (z.ExcludeSpecies == null || z.ExcludeSpecies.Length == 0))
                || z.DensityMultiplier < 0.999f;
            if (!affectsGrass) continue;

            var rel = (z.LocalCenter - anchor).ToFloat();
            double maxR = patchRadius + z.BoundingRadius;
            if ((double)rel.LengthSquared() > maxR * maxR) continue;

            float effDensity = z.Excludes("MeadowGrass", FoliageCategory.Grass) ? 0f : z.DensityMultiplier;
            packed[count++] = new GrassPass.GpuGrassMaskZone
            {
                CenterAndBoundR = new Vector4(rel, z.BoundingRadius),
                InvRot = new Vector4(z.InverseLocalRotation.X, z.InverseLocalRotation.Y, z.InverseLocalRotation.Z, z.InverseLocalRotation.W),
                HalfExtentsAndShape = new Vector4(z.HalfExtents, (float)z.Shape),
                Params = new Vector4(z.Radius, z.Falloff, effDensity, z.ScaleMultiplier)
            };
        }
        return packed;
    }

    private static uint[] BuildMaskGrid(GrassPass.GpuGrassMaskZone[] zones, int count, Vector3 tanU, Vector3 tanV)
    {
        var grid = new uint[GrassPass.MaskGridTotalUints];
        if (count <= 0) return grid;

        int cursor = 0;
        BinCascade(grid, zones, count, tanU, tanV, headerBase: 0, GrassPass.NearPatchSizeMeters, ref cursor);
        BinCascade(grid, zones, count, tanU, tanV, headerBase: GrassPass.MaskGridDim * GrassPass.MaskGridDim, GrassPass.FarPatchSizeMeters, ref cursor);
        return grid;
    }

    private static void BinCascade(uint[] grid, GrassPass.GpuGrassMaskZone[] zones, int count, Vector3 tanU, Vector3 tanV, int headerBase, float patchSize, ref int cursor)
    {
        const int Dim = GrassPass.MaskGridDim;
        const int Cells = Dim * Dim;
        Span<int> counts = stackalloc int[Cells];
        Span<int> offsets = stackalloc int[Cells];
        Span<int> writePos = stackalloc int[Cells];
        counts.Clear();

        float invSize = 1f / patchSize;
        for (int zi = 0; zi < count; zi++)
        {
            var cbr = zones[zi].CenterAndBoundR;
            var rel = new Vector3(cbr.X, cbr.Y, cbr.Z);
            float u = Vector3.Dot(rel, tanU);
            float v = Vector3.Dot(rel, tanV);
            float r = cbr.W + 0.85f;

            int x0 = (int)MathF.Floor(((u - r) * invSize + 0.5f) * Dim);
            int x1 = (int)MathF.Floor(((u + r) * invSize + 0.5f) * Dim);
            int y0 = (int)MathF.Floor(((v - r) * invSize + 0.5f) * Dim);
            int y1 = (int)MathF.Floor(((v + r) * invSize + 0.5f) * Dim);
            if (x1 < 0 || x0 >= Dim || y1 < 0 || y0 >= Dim) continue;

            x0 = Math.Max(0, x0); x1 = Math.Min(Dim - 1, x1);
            y0 = Math.Max(0, y0); y1 = Math.Min(Dim - 1, y1);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    counts[y * Dim + x]++;
        }

        for (int c = 0; c < Cells; c++)
        {
            int n = Math.Min(counts[c], Math.Max(0, GrassPass.MaskGridMaxEntries - cursor));
            offsets[c] = cursor;
            writePos[c] = cursor;
            cursor += n;
            grid[headerBase + c] = ((uint)offsets[c] << 10) | ((uint)n & 0x3FFu);
        }

        for (int zi = 0; zi < count; zi++)
        {
            var cbr = zones[zi].CenterAndBoundR;
            var rel = new Vector3(cbr.X, cbr.Y, cbr.Z);
            float u = Vector3.Dot(rel, tanU);
            float v = Vector3.Dot(rel, tanV);
            float r = cbr.W + 0.85f;

            int x0 = (int)MathF.Floor(((u - r) * invSize + 0.5f) * Dim);
            int x1 = (int)MathF.Floor(((u + r) * invSize + 0.5f) * Dim);
            int y0 = (int)MathF.Floor(((v - r) * invSize + 0.5f) * Dim);
            int y1 = (int)MathF.Floor(((v + r) * invSize + 0.5f) * Dim);
            if (x1 < 0 || x0 >= Dim || y1 < 0 || y0 >= Dim) continue;

            x0 = Math.Max(0, x0); x1 = Math.Min(Dim - 1, x1);
            y0 = Math.Max(0, y0); y1 = Math.Min(Dim - 1, y1);
            for (int y = y0; y <= y1; y++)
            {
                int row = y * Dim;
                for (int x = x0; x <= x1; x++)
                {
                    int c = row + x;
                    int cap = offsets[c] + (int)(grid[headerBase + c] & 0x3FFu);
                    if (writePos[c] < cap)
                        grid[GrassPass.MaskGridHeaderCount + writePos[c]++] = (uint)zi;
                }
            }
        }
    }

    private static void BuildCascade(
        PlanetGround ground,
        float relief,
        float seaLevelRatio,
        BiomePrototype[] biomes,
        Vector3D<double> anchor,
        Vector3 tanU,
        Vector3 tanV,
        float size,
        out Vector4[] heights,
        out byte[] biomeBytes)
    {
        const int N = GrassPass.SnapshotSize;
        double seaLevelMeters = seaLevelRatio * relief;
        double normalEps = Math.Max(0.85, size / N) / ground.Radius;

        var hArr = new Vector4[N * N];
        var bArr = new byte[N * N * 4];

        Parallel.For(0, N, y =>
        {
            float vM = ((y + 0.5f) / N - 0.5f) * size;
            for (int x = 0; x < N; x++)
            {
                float uM = ((x + 0.5f) / N - 0.5f) * size;
                var approx = anchor + (tanU * uM + tanV * vM).ToDouble();
                var dir = Vector3D.Normalize(approx);
                var gp = ground.At(dir);
                var surfPos = dir * (ground.Radius + gp.Height);

                double hA = ground.HeightOf(Vector3D.Normalize(dir + tanU.ToDouble() * normalEps));
                double hB = ground.HeightOf(Vector3D.Normalize(dir + tanV.ToDouble() * normalEps));
                float stepM = (float)(normalEps * ground.Radius);
                Vector3 pUp = dir.ToFloat();
                Vector3 sNorm = Vector3.Normalize(pUp * stepM - tanU * (float)(hA - gp.Height) - tanV * (float)(hB - gp.Height));
                float slopeDot = Vector3.Dot(sNorm, pUp);

                int idx = y * N + x;
                hArr[idx] = new Vector4((surfPos - anchor).ToFloat(), slopeDot);

                float density = 0f, heightScale = 0.72f, dryness = 0f;
                // Negative local water depth = meters above local water table (+20 m inside dry sub-sea-level basins; < 0 inside highland lakes!)
                float altAboveSea = -ground.WaterDepthAt(dir, gp.Height);
                // Gentle sandy beaches stay bare sand up to ~2.4-3.6 m (transitioning via dry coastal dune grass),
                // while steep rocky headlands keep turf growing closer to the cliff rim.
                float gentleBeach = Math.Clamp((slopeDot - 0.90f) / 0.06f, 0f, 1f);
                float minGrassAlt = 1.35f + gentleBeach * 1.35f;
                if (altAboveSea > minGrassAlt && slopeDot > 0.74f && biomes.Length > 0)
                {
                    var biome = NearestBiome(gp, biomes);
                    switch (biome.Ground)
                    {
                        case GroundLayer.Grass:
                            bool isWarmDry = biome.Temperature > 70f || biome.Precipitation < 0.35f;
                            density = isWarmDry ? 0.76f : 0.98f;
                            heightScale = isWarmDry ? 0.80f : 0.92f;
                            dryness = biome.Temperature > 70f ? 0.78f : (biome.Precipitation < 0.35f ? 0.55f : 0.08f);
                            break;
                        case GroundLayer.LeafLitter:
                            density = 0.48f;
                            heightScale = 0.60f;
                            dryness = 0.14f;
                            break;
                        case GroundLayer.Soil:
                            density = 0.38f;
                            heightScale = 0.52f;
                            dryness = 0.48f;
                            break;
                        default:
                            density = 0f;
                            break;
                    }

                    // Smooth coastal dune-grass fringe: sparser and sun-bleached right above the beach berm
                    float shoreFade = Math.Clamp((altAboveSea - minGrassAlt) / (1.25f + gentleBeach * 1.1f), 0f, 1f);
                    density *= shoreFade;
                    if (gentleBeach > 0.1f && altAboveSea < minGrassAlt + 3.2f)
                    {
                        float duneT = (1f - Math.Clamp((altAboveSea - minGrassAlt) / 3.2f, 0f, 1f)) * gentleBeach;
                        dryness = Math.Clamp(dryness + duneT * 0.45f, 0f, 0.98f);
                        heightScale *= 1f - duneT * 0.25f;
                    }

                    density *= 1f - Math.Clamp((altAboveSea - 420f) / 140f, 0f, 1f);
                    density *= Math.Clamp((slopeDot - 0.74f) / 0.12f, 0f, 1f);
                }

                bArr[idx * 4 + 0] = (byte)Math.Clamp((int)(density * 255f + 0.5f), 0, 255);
                bArr[idx * 4 + 1] = (byte)Math.Clamp((int)(heightScale * 255f + 0.5f), 0, 255);
                bArr[idx * 4 + 2] = (byte)Math.Clamp((int)(dryness * 255f + 0.5f), 0, 255);
                bArr[idx * 4 + 3] = 255;
            }
        });

        heights = hArr;
        biomeBytes = bArr;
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
        p[0] = NormalizePlane(new Vector4(m.M14 + m.M11, m.M24 + m.M21, m.M34 + m.M31, m.M44 + m.M41));
        p[1] = NormalizePlane(new Vector4(m.M14 - m.M11, m.M24 - m.M21, m.M34 - m.M31, m.M44 - m.M41));
        p[2] = NormalizePlane(new Vector4(m.M14 + m.M12, m.M24 + m.M22, m.M34 + m.M32, m.M44 + m.M42));
        p[3] = NormalizePlane(new Vector4(m.M14 - m.M12, m.M24 - m.M22, m.M34 - m.M32, m.M44 - m.M42));
        p[4] = NormalizePlane(new Vector4(m.M13,         m.M23,         m.M33,         m.M43));
        p[5] = NormalizePlane(new Vector4(m.M14 - m.M13, m.M24 - m.M23, m.M34 - m.M33, m.M44 - m.M43));
    }

    private static Vector4 NormalizePlane(Vector4 pl)
    {
        float l = MathF.Sqrt(pl.X * pl.X + pl.Y * pl.Y + pl.Z * pl.Z);
        return l > 1e-6f ? pl / l : pl;
    }
}

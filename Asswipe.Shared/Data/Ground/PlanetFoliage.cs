using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Nature;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ground;

/// <summary>Identifies one fixed-resolution CubeSphere foliage scatter cell (independent of terrain mesh LOD).</summary>
public readonly record struct FoliageCellKey(int Tier, int Side, int X, int Y);

/// <summary>One deterministically scattered tree, shrub, grass tuft, or boulder in planet-local coordinates.</summary>
public readonly struct FoliageInstance
{
    public readonly FoliageId Id;
    public readonly string SpeciesId;
    public readonly Vector3D<double> PlanetLocalPos;
    public readonly Quaternion PlanetLocalRot;
    public readonly float Scale;
    public readonly Vector4 Tint;
    public readonly float WindPhase;

    public FoliageInstance(FoliageId id, string speciesId, Vector3D<double> planetLocalPos, Quaternion planetLocalRot, float scale, Vector4 tint, float windPhase)
    {
        Id = id;
        SpeciesId = speciesId;
        PlanetLocalPos = planetLocalPos;
        PlanetLocalRot = planetLocalRot;
        Scale = scale;
        Tint = tint;
        WindPhase = windPhase;
    }
}

/// <summary>
/// Deterministic ecological micro-site signals at one planetary surface location — shared by Macro (trees/rocks),
/// Clutter (shrubs/understory/groundcover), and future Plant Editor species so all forest strata couple naturally.
/// </summary>
public readonly record struct ForestMicroSite(
    float StandCanopy,      // 0..1 coherent woodland macro-stand density (shared across all strata)
    float EdgeFactor,       // 0..1 peak at forest-meadow ecotone margins (0.24..0.52 standCanopy)
    float CanopyGap,        // 0..1 sunlit blowdown / senescence glade opening inside dense woods
    float Wetness,          // -1 (dry exposed ridge/crest) .. +1 (moist concave valley/gully/swale)
    float EquatorExposure,  // -1 (cool pole-facing slope) .. +1 (warm equator-facing slope)
    float TreelineStress);  // 0 (fertile lowland) .. 1 (stunted upper alpine treeline)

/// <summary>
/// Pure, deterministic planetary forest &amp; foliage scatter engine shared by both Client (rendering + local colliders)
/// and Server (authoritative tree chopping/colliders).
/// <para>
/// Implements process-informed forest ecology (Makowski et al. "Synthetic Silviculture", Lane &amp; Prusinkiewicz):
/// <list type="bullet">
/// <item><b>Vertical stratification &amp; multi-cohort age structure</b>: reverse-J distribution of veteran giants,
/// co-dominant canopy trees, suppressed understory, and young colonizing saplings.</item>
/// <item><b>Inter-tree crown self-thinning</b>: deterministic priority-sorted spatial competition prevents overlapping
/// trunks/boulders while letting smaller saplings/understory nestle outside dominant cores.</item>
/// <item><b>Topographic microclimates</b>: 4-probe terrain concavity (wetness/gullies vs dry ridges), spherical solar
/// aspect (cool pole-facing vs warm equator-facing slopes), and upper treeline stunting (Krummholz).</item>
/// <item><b>Coupled strata, ecotones &amp; canopy gaps</b>: shared woodland stand and blowdown-gap fields drive lush
/// forest-edge shrub mantels, sunlit gap regeneration, and shade-filtered forest floors.</item>
/// </list>
/// </para>
/// </summary>
public static class PlanetFoliage
{
    public const int TierMacro = 0;   // Trees & Rocks
    public const int TierClutter = 1; // Shrubs, Understory & GroundCover

    public const double MacroTargetCellMeters = 64.0;
    public const double ClutterTargetCellMeters = 20.0;

    /// <summary>Number of cells along one CubeSphere face edge for the requested tier.</summary>
    public static int CellsPerSide(PlanetGround ground, int tier)
    {
        double faceArc = ground.Radius * (Math.PI * 0.5);
        double target = tier == TierMacro ? MacroTargetCellMeters : ClutterTargetCellMeters;
        int level = Math.Clamp((int)Math.Round(Math.Log2(Math.Max(1.0, faceArc / target))), 0, 14);
        return 1 << level;
    }

    public static double CellWidthMeters(PlanetGround ground, int tier)
        => ground.Radius * (Math.PI * 0.5) / CellsPerSide(ground, tier);

    /// <summary>Center point of a cell on the planet's base sphere (m from planet center).</summary>
    public static Vector3D<double> CellCenterOnSphere(PlanetGround ground, FoliageCellKey key)
    {
        int n = CellsPerSide(ground, key.Tier);
        double u = (key.X + 0.5) * 2.0 / n - 1.0;
        double v = (key.Y + 0.5) * 2.0 / n - 1.0;
        return CubeSphere.Direction(key.Side, u, v) * ground.Radius;
    }

    /// <summary>
    /// Evaluates shared woodland stand density, forest-edge ecotone, blowdown canopy gaps, topographic wetness
    /// (terrain concavity), spherical solar aspect, and treeline stress at one surface point.
    /// </summary>
    public static ForestMicroSite EvaluateMicroSite(
        in Vector3D<double> planetLocalPos,
        in Vector3 up,
        in Vector3 surfNormal,
        float slopeDot,
        float laplacianMeters,
        float altAboveSea,
        float minAlt,
        float maxAlt,
        int planetSeed)
    {
        // 1. Coherent multi-scale woodland stand field shared across ALL strata (trees, saplings, shrubs, groundcover)
        float standMacro = GroundNoise.At(planetLocalPos / 165.0, (uint)planetSeed ^ 0x4F0E57u) * 0.5f + 0.5f;
        float standLobe  = GroundNoise.At(planetLocalPos / 52.0,  (uint)planetSeed ^ 0x7B31C9u) * 0.5f + 0.5f;
        float standCanopy = Math.Clamp(standMacro * 0.68f + standLobe * 0.32f, 0f, 1f);

        // 2. Ecotone / forest-edge mantel peaks cleanly along the transition band (0.26..0.52 standCanopy)
        float edgeDist = MathF.Abs(standCanopy - 0.38f);
        float edgeFactor = Math.Clamp(1f - edgeDist / 0.16f, 0f, 1f);
        edgeFactor *= edgeFactor * (3f - 2f * edgeFactor);

        // 3. Localized canopy blowdown / senescence gaps (12-26 m sunlit clearings inside dense forest stands)
        float gapNoise = GroundNoise.At(planetLocalPos / 26.0, (uint)planetSeed ^ 0x91E4A3u) * 0.5f + 0.5f;
        float interiorMask = SmoothStep(0.46f, 0.64f, standCanopy);
        float canopyGap = SmoothStep(0.71f, 0.86f, gapNoise) * interiorMask;

        // 4. Topographic Wetness Index proxy: concave gullies/swales (laplacian > 0) collect water,
        //    convex ridges (laplacian < 0) and steep slopes drain rapidly.
        float concavity = Math.Clamp(laplacianMeters * 0.55f, -1f, 1f);
        float slopeDrain = Math.Clamp((1f - slopeDot) * 3.0f, 0f, 0.75f);
        float valleyMoisture = GroundNoise.At(planetLocalPos / 95.0, (uint)planetSeed ^ 0x3C82D1u) * 0.25f;
        float wetness = Math.Clamp(concavity - slopeDrain * 0.55f + valleyMoisture, -1f, 1f);

        // 5. Spherical solar aspect: tangent pointing toward the planet's equator (works in both hemispheres!)
        Vector3 toEquator = new Vector3(0f, up.Y >= 0f ? -1f : 1f, 0f);
        toEquator -= up * Vector3.Dot(toEquator, up);
        float eqLen2 = toEquator.LengthSquared();
        float equatorExposure = 0f;
        if (eqLen2 > 1e-4f)
        {
            toEquator /= MathF.Sqrt(eqLen2);
            // Project terrain slope vector onto equator-facing direction (gentle-to-steep slopes shift microclimate)
            Vector3 slopeHorizontal = surfNormal - up * slopeDot;
            equatorExposure = Math.Clamp(Vector3.Dot(slopeHorizontal, toEquator) * 2.6f, -1f, 1f);
        }

        // 6. Alpine / upper treeline stress over the top 28% of a species' altitude band
        float altSpan = MathF.Max(20f, maxAlt - minAlt);
        float altFrac = Math.Clamp((altAboveSea - minAlt) / altSpan, 0f, 1f);
        float treelineStress = SmoothStep(0.72f, 1.0f, altFrac);

        return new ForestMicroSite(standCanopy, edgeFactor, canopyGap, wetness, equatorExposure, treelineStress);
    }

    private struct Candidate
    {
        public FoliageInstance Instance;
        public FoliageStratum Stratum;
        public float CrownRadius;
        public float Priority;
        public bool IsRock;
        public bool IsSapling;
    }

    /// <summary>
    /// Deterministically scatters all instances in one CubeSphere cell. Safe to run on background threads.
    /// </summary>
    public static List<FoliageInstance> ScatterCell(
        PlanetGround ground,
        int planetSeed,
        float relief,
        float seaLevelRatio,
        IReadOnlyList<BiomePrototype> biomes,
        IReadOnlyDictionary<string, FoliageSpeciesPrototype> speciesTable,
        FoliageCellKey key,
        FoliageZoneSnapshot zones,
        FoliageOverrideStore? overrides = null)
    {
        var results = new List<FoliageInstance>();
        if (biomes.Count == 0 || speciesTable.Count == 0) return results;

        int cellsPerSide = CellsPerSide(ground, key.Tier);
        double cellWidth = ground.Radius * (Math.PI * 0.5) / cellsPerSide;
        double cellAreaHectares = (cellWidth * cellWidth) / 10000.0;
        double seaLevelMeters = seaLevelRatio * relief;

        double uMin = key.X * 2.0 / cellsPerSide - 1.0;
        double uMax = (key.X + 1) * 2.0 / cellsPerSide - 1.0;
        double vMin = key.Y * 2.0 / cellsPerSide - 1.0;
        double vMax = (key.Y + 1) * 2.0 / cellsPerSide - 1.0;

        var centerDir = CubeSphere.Direction(key.Side, (uMin + uMax) * 0.5, (vMin + vMax) * 0.5);
        var centerPt = ground.At(centerDir);
        var cellCenter = centerDir * (ground.Radius + centerPt.Height);
        double cellBoundRadius = cellWidth * 0.85 + Math.Max(40.0, relief * 0.05);

        bool anyZones = zones.AnyOverlapsSphere(cellCenter, cellBoundRadius);
        HashSet<string>? promotedInCell = null;
        if (anyZones)
        {
            promotedInCell = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            zones.CollectPromotedSpecies(cellCenter, cellBoundRadius, promotedInCell);
        }

        // Gather candidate species across all biomes present on this planet + any zone-promoted species,
        // filtered to this cell's tier (Macro = Tree/Rock, Clutter = Shrub/Grass).
        // Using a deterministic sorted list guarantees identical slot assignment across platforms!
        var candidateSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int b = 0; b < biomes.Count; b++)
        {
            var list = biomes[b].Foliage;
            for (int f = 0; f < list.Count; f++)
            {
                if (speciesTable.TryGetValue(list[f].Species, out var sp) && MatchesTier(sp.Category, key.Tier))
                    candidateSet.Add(sp.ID);
            }
        }
        if (promotedInCell != null)
        {
            foreach (var spId in promotedInCell)
                if (speciesTable.TryGetValue(spId, out var sp) && MatchesTier(sp.Category, key.Tier))
                    candidateSet.Add(sp.ID);
        }
        if (candidateSet.Count == 0) return results;

        var orderedSpecies = candidateSet.OrderBy(s => s, StringComparer.Ordinal).ToArray();
        // Quick ocean reject: if center + 4 corners are all well below sea level, skip cell!
        var pt00 = ground.At(CubeSphere.Direction(key.Side, uMin, vMin));
        var pt10 = ground.At(CubeSphere.Direction(key.Side, uMax, vMin));
        var pt01 = ground.At(CubeSphere.Direction(key.Side, uMin, vMax));
        var pt11 = ground.At(CubeSphere.Direction(key.Side, uMax, vMax));
        if (centerPt.Height < seaLevelMeters - 18.0 &&
            pt00.Height < seaLevelMeters - 10.0 &&
            pt10.Height < seaLevelMeters - 10.0 &&
            pt01.Height < seaLevelMeters - 10.0 &&
            pt11.Height < seaLevelMeters - 10.0)
            return results;

        // Single-biome cell fast path: when center and all 4 corners share one biome (~90% of planet cells),
        // species absent from that biome (and not zone-promoted) skip ground.At() while keeping identical slotCursor IDs!
        BiomePrototype? uniformBiome = null;
        if (!anyZones)
        {
            var bCenter = NearestBiome(centerPt, biomes);
            if (NearestBiome(pt00, biomes) == bCenter &&
                NearestBiome(pt10, biomes) == bCenter &&
                NearestBiome(pt01, biomes) == bCenter &&
                NearestBiome(pt11, biomes) == bCenter)
                uniformBiome = bCenter;
        }

        double normalEps = Math.Max(0.75, cellWidth / 48.0) / ground.Radius;
        double curvatureEps = Math.Max(4.0, cellWidth / 12.0) / ground.Radius;
        int slotCursor = 0;
        int maxCellInstances = key.Tier == TierMacro ? 192 : 160;
        bool isMacro = key.Tier == TierMacro;
        var candidates = new List<Candidate>(maxCellInstances);

        for (int sIdx = 0; sIdx < orderedSpecies.Length; sIdx++)
        {
            var species = speciesTable[orderedSpecies[sIdx]];
            var stratum = species.EffectiveStratum;

            // Peak density across biomes (or zone promotion) determines jittered sub-grid size for this species.
            float maxDensityHa = 0f;
            for (int b = 0; b < biomes.Count; b++)
            {
                var list = biomes[b].Foliage;
                for (int f = 0; f < list.Count; f++)
                    if (string.Equals(list[f].Species, species.ID, StringComparison.OrdinalIgnoreCase))
                        maxDensityHa = MathF.Max(maxDensityHa, list[f].DensityPerHectare);
            }
            if (anyZones) maxDensityHa = MathF.Max(maxDensityHa * 1.6f, 65f);
            if (maxDensityHa <= 0.01f) continue;

            // Slightly oversample candidate grid on Macro so self-thinning competition still achieves full lush forest density
            double oversample = isMacro && species.Category == FoliageCategory.Tree ? 1.25 : 1.0;
            double expectedCount = maxDensityHa * cellAreaHectares * oversample;
            int gridN = Math.Clamp((int)Math.Ceiling(Math.Sqrt(Math.Max(1.0, expectedCount))), 1, isMacro ? 13 : 11);
            double maxGridCount = gridN * gridN;

            if (uniformBiome != null && FindEntry(uniformBiome, species.ID) == null)
            {
                slotCursor += gridN * gridN;
                if (slotCursor > FoliageId.MaxSlotsPerCell) goto ResolveCompetition;
                continue;
            }

            uint speciesHash = HashString(species.ID);

            for (int gy = 0; gy < gridN; gy++)
            {
                for (int gx = 0; gx < gridN; gx++)
                {
                    int slot = slotCursor++;
                    if (slot > FoliageId.MaxSlotsPerCell) goto ResolveCompetition;

                    ulong h0 = Mix64((uint)planetSeed, (uint)key.Tier, (uint)key.Side, (uint)key.X, (uint)key.Y, speciesHash ^ (uint)(gy * 31 + gx * 997));
                    float jx = 0.12f + 0.76f * Rand01(h0);
                    float jy = 0.12f + 0.76f * Rand01(h0 >> 21);

                    // Subtle parent-tree / micro-grove clumping bias pulls jitter toward local seed-dispersal centers
                    if (species.ClumpAffinity > 0.01f && gridN >= 3)
                    {
                        ulong clumpH = Mix64((uint)planetSeed, (uint)key.Side, (uint)(key.X * 16 + (gx >> 1)), (uint)(key.Y * 16 + (gy >> 1)), speciesHash, 0xC10B5u);
                        float cx = 0.25f + 0.50f * Rand01(clumpH);
                        float cy = 0.25f + 0.50f * Rand01(clumpH >> 21);
                        float pull = species.ClumpAffinity * 0.42f;
                        jx += (cx - jx) * pull;
                        jy += (cy - jy) * pull;
                    }

                    double fu = uMin + (uMax - uMin) * ((gx + jx) / gridN);
                    double fv = vMin + (vMax - vMin) * ((gy + jy) / gridN);
                    var dir = CubeSphere.Direction(key.Side, fu, fv);

                    var gp = ground.At(dir);
                    float altAboveSea = gp.Height - (float)seaLevelMeters;
                    if (altAboveSea < species.MinAltitude || altAboveSea > species.MaxAltitude) continue;

                    // Pick dominant biome (identical climate distance metric as GroundCover.Of & terrain.frag)
                    var biome = NearestBiome(gp, biomes);
                    BiomeFoliageEntry? entry = FindEntry(biome, species.ID);

                    var planetLocalPos = dir * (ground.Radius + gp.Height);
                    // Trees & boulders reserve crown/hull clearance against roads, buildings, and clearings
                    // so branches never overhang the middle of a street or clip through a house roof!
                    float crownClearance = species.Category == FoliageCategory.Tree
                        ? MathF.Min(species.EffectiveCrownRadius * 0.55f, 2.6f)
                        : (species.Category == FoliageCategory.Rock ? MathF.Min(species.EffectiveCrownRadius * 0.45f, 1.0f) : 0f);
                    var zoneEval = anyZones
                        ? zones.Evaluate(planetLocalPos, species.ID, species.Category, crownClearance)
                        : FoliageZoneSnapshot.ZoneEvaluation.Neutral;

                    // Gradual clearing transition factor (0 = hard cut on road/building, 0..1 = gradual woodland cutback margin)
                    float clearingOpenness = anyZones ? Math.Clamp(zoneEval.DensityMultiplier, 0f, 1f) : 1f;
                    bool inClearingMargin = anyZones && clearingOpenness < 0.995f && zoneEval.PromotedDensityPerHectare <= 0.01f;

                    float effectiveDensityHa = entry != null
                        ? entry.DensityPerHectare * zoneEval.DensityMultiplier + zoneEval.PromotedDensityPerHectare
                        : zoneEval.PromotedDensityPerHectare;

                    // Extra smooth thinning for towering canopy trees inside a road/building cutback margin
                    if (inClearingMargin && stratum == FoliageStratum.Canopy)
                        effectiveDensityHa *= 0.35f + 0.65f * clearingOpenness;

                    if (effectiveDensityHa <= 0.01f) continue;

                    // Analytical terrain surface normal + 4-probe topographic concavity (valley wetness vs exposed ridge)
                    var up = dir.ToFloat();
                    Vector3 tanA = MathF.Abs(up.Y) < 0.92f
                        ? Vector3.Normalize(Vector3.Cross(Vector3.UnitY, up))
                        : Vector3.Normalize(Vector3.Cross(Vector3.UnitX, up));
                    Vector3 tanB = Vector3.Cross(up, tanA);

                    double hA = ground.HeightOf(Vector3D.Normalize(dir + tanA.ToDouble() * normalEps));
                    double hB = ground.HeightOf(Vector3D.Normalize(dir + tanB.ToDouble() * normalEps));
                    float stepM = (float)(normalEps * ground.Radius);
                    Vector3 surfNormal = Vector3.Normalize(up * stepM - tanA * (float)(hA - gp.Height) - tanB * (float)(hB - gp.Height));

                    float slopeDot = Vector3.Dot(surfNormal, up);
                    if (slopeDot < species.MinSlopeDot) continue;

                    // Coastal geomorphology scatter rules:
                    //  - Keep non-coastal trees & bushes off gentle sandy beaches (< 3.0 m above sea level), while allowing
                    //    coastal-adapted palms (MinAltitude < 1.2 m, including PalmTree, JunglePalm, and Plant Editor palms)
                    //  - Keep flat sandy swash beaches clean of boulders while clustering talus boulders at steep cliff bases
                    bool coastalRockCandidate = species.Category == FoliageCategory.Rock && altAboveSea < 6.0f;
                    bool coastalAdapted = species.MinAltitude < 1.2f && species.Category == FoliageCategory.Tree;
                    if (altAboveSea < 3.0f && slopeDot > 0.91f && species.Category is FoliageCategory.Tree or FoliageCategory.Shrub &&
                        !coastalAdapted)
                        continue;

                    // Topographic wetness (Laplacian curvature over ~5 m neighborhood: positive in gullies, negative on ridges)
                    double hPosA = ground.HeightOf(Vector3D.Normalize(dir + tanA.ToDouble() * curvatureEps));
                    double hNegA = ground.HeightOf(Vector3D.Normalize(dir - tanA.ToDouble() * curvatureEps));
                    double hPosB = ground.HeightOf(Vector3D.Normalize(dir + tanB.ToDouble() * curvatureEps));
                    double hNegB = ground.HeightOf(Vector3D.Normalize(dir - tanB.ToDouble() * curvatureEps));
                    float laplacian = (float)((hPosA + hNegA + hPosB + hNegB) * 0.25 - gp.Height);

                    var site = EvaluateMicroSite(planetLocalPos, up, surfNormal, slopeDot, laplacian, altAboveSea, species.MinAltitude, species.MaxAltitude, planetSeed);

                    // Ecological density modulation:
                    // 1. Macro grove/clearing clumping (respecting shared woodland stand & biome threshold)
                    float clusterScale = entry?.ClusterScale ?? 140f;
                    float clusterThreshold = entry?.ClusterThreshold ?? 0.25f;
                    if (clusterScale > 1f && clusterThreshold > 0.01f && zoneEval.PromotedDensityPerHectare <= 0.01f)
                    {
                        float speciesPatch = GroundNoise.At(planetLocalPos / clusterScale, (uint)planetSeed ^ speciesHash ^ 0x51A7u) * 0.5f + 0.5f;
                        // Blend shared stand canopy with species-specific patchiness so mixed species form coherent groves
                        // while still creating natural species-dominated pockets inside a forest!
                        float clump = stratum == FoliageStratum.Rock
                            ? speciesPatch
                            : (stratum == FoliageStratum.Canopy ? site.StandCanopy * 0.62f + speciesPatch * 0.38f : site.StandCanopy * 0.35f + speciesPatch * 0.65f);

                        // Forest-edge & canopy-gap species (shrubs/herbs) can thrive right along edges even where raw clump is low
                        float edgeAllowance = species.EdgeAffinity * MathF.Max(site.EdgeFactor, site.CanopyGap) * 0.24f;
                        if (clump + edgeAllowance < clusterThreshold) continue;

                        float groveBoost = Math.Clamp((clump + edgeAllowance - clusterThreshold) / MathF.Max(0.15f, 1f - clusterThreshold), 0.30f, 1.38f);
                        effectiveDensityHa *= groveBoost;
                    }

                    // 2. Moisture / ridge-vs-valley niche & solar aspect niche
                    float moistureFit = 1f + species.MoisturePreference * site.Wetness * 0.55f;
                    // Cool pole-facing slopes favor moisture-loving / conifer species; warm equator-facing slopes favor dry/sun species
                    float aspectFit = 1f + (-species.MoisturePreference * 0.30f) * site.EquatorExposure;
                    effectiveDensityHa *= Math.Clamp(moistureFit * aspectFit, 0.35f, 1.65f);

                    // 3. Stratum-specific forest dynamics (Canopy gaps, Forest-Edge Ecotone Mantel, Understory Shade Filter)
                    bool isGapRegen = false;
                    if (stratum == FoliageStratum.Canopy)
                    {
                        // Blowdown canopy gaps exclude mature canopy trees (leaving occasional young gap-filling saplings!)
                        if (site.CanopyGap > 0.45f)
                        {
                            effectiveDensityHa *= 0.28f;
                            isGapRegen = true;
                        }
                        // Thin trees gradually approaching upper alpine treeline
                        effectiveDensityHa *= 1f - site.TreelineStress * 0.65f;
                    }
                    else if (stratum is FoliageStratum.Shrub or FoliageStratum.Understory or FoliageStratum.GroundCover)
                    {
                        // Lush ecotone shrub mantel wrapping every forest edge + burst of regeneration inside canopy gaps!
                        float edgeBurst = 1f + species.EdgeAffinity * (site.EdgeFactor * 1.25f + site.CanopyGap * 1.15f);
                        // Under dense closed canopy (outside gaps), shade-intolerant shrubs thin naturally so forest floors stay walkable
                        float closedCanopy = SmoothStep(0.55f, 0.85f, site.StandCanopy) * (1f - site.CanopyGap);
                        float shadeSurvival = Math.Clamp(1f - closedCanopy * (1f - species.ShadeTolerance) * 0.82f, 0.16f, 1f);
                        effectiveDensityHa *= edgeBurst * shadeSurvival;
                    }
                    else if (stratum == FoliageStratum.Rock)
                    {
                        // Boulders cluster naturally on convex rocky ridges, steeper slopes, and alpine talus
                        float talusBoost = 1f + MathF.Max(0f, -site.Wetness) * 0.55f + (1f - slopeDot) * 2.2f + site.TreelineStress * 0.8f;
                        effectiveDensityHa *= talusBoost;
                        if (coastalRockCandidate) effectiveDensityHa *= 2.4f;
                    }

                    // Acceptance probability against stratified grid capacity
                    float prob = (float)Math.Clamp((effectiveDensityHa * cellAreaHectares) / maxGridCount, 0.0, 1.0);
                    float roll = Rand01(h0 >> 42);
                    if (roll > prob) continue;
                    if (coastalRockCandidate && slopeDot > 0.92f && (altAboveSea < 1.5f || roll > prob / 2.4f))
                        continue;

                    var id = FoliageId.Create(planetSeed, key.Tier, key.Side, key.X, key.Y, slot);

                    ulong h1 = Mix64(h0 ^ (uint)zoneEval.SeedOffset, speciesHash, (uint)slot, 0xA511E9B3u, 0x63D83595u, 0x9E3779B9u);

                    // 4. Multi-cohort age & height structure (reverse-J: veteran giants + canopy + young saplings)
                    float uScale = Rand01(h1);
                    float cohortRoll = Rand01(Mix64(h1, 7u, 19u, 43u, 61u, 83u));
                    float baseScale = species.MinScale + (species.MaxScale - species.MinScale) * uScale;
                    bool isSapling = false;
                    float ageFactor = 1f;

                    if (stratum == FoliageStratum.Canopy && species.CohortSpread > 0.01f)
                    {
                        float spread = species.CohortSpread;
                        if (isGapRegen)
                        {
                            // Sunlit canopy gaps regenerate with bright young saplings/poles
                            ageFactor = 0.52f + 0.34f * uScale;
                            isSapling = true;
                        }
                        else if (site.EdgeFactor > 0.55f && cohortRoll < 0.55f)
                        {
                            // Forest edges naturally taper down with younger colonizing saplings
                            ageFactor = 0.56f + 0.36f * uScale;
                            isSapling = true;
                        }
                        else if (cohortRoll < 0.14f && site.StandCanopy > 0.52f && site.TreelineStress < 0.3f && site.Wetness > -0.25f && clearingOpenness >= 0.78f)
                        {
                            // Veteran emergent giants in deep, fertile, sheltered groves (never right against roads/buildings!)
                            ageFactor = 1.0f + (0.20f + 0.16f * uScale) * spread;
                        }
                        else if (cohortRoll > 0.72f)
                        {
                            // Suppressed understory saplings scattered beneath the main canopy
                            ageFactor = 1.0f - (0.36f - 0.16f * uScale) * spread;
                            isSapling = true;
                        }

                        // Moist sheltered valleys grow taller trees; dry exposed ridges & alpine treeline stunt growth (Krummholz)
                        float siteVigor = 1f + site.Wetness * 0.16f - site.TreelineStress * 0.36f - (1f - slopeDot) * 0.25f;
                        ageFactor *= Math.Clamp(siteVigor, 0.50f, 1.24f);

                        // Gradual woodland cutback near roads & buildings: trees step down naturally into shorter edge saplings
                        if (inClearingMargin)
                        {
                            ageFactor *= 0.52f + 0.48f * clearingOpenness;
                            if (clearingOpenness < 0.55f) isSapling = true;
                        }
                    }
                    else if (stratum is FoliageStratum.Shrub or FoliageStratum.Understory or FoliageStratum.GroundCover)
                    {
                        // Lusher, fuller shrubs in moist hollows, edges, and gaps; smaller in dry rocky soil & near road verges
                        float shrubVigor = 1f + site.Wetness * 0.22f + MathF.Max(site.EdgeFactor, site.CanopyGap) * 0.18f - site.TreelineStress * 0.28f;
                        ageFactor = Math.Clamp(shrubVigor, 0.55f, 1.32f);
                        if (inClearingMargin) ageFactor *= 0.72f + 0.28f * clearingOpenness;
                    }

                    float scale = MathF.Max(0.28f, baseScale * ageFactor) * zoneEval.ScaleMultiplier;
                    float yaw = Rand01(h1 >> 21) * MathF.Tau;
                    float windPhase = Rand01(h1 >> 42) * MathF.Tau;

                    // Trees grow phototropically upward (slight lean away from steep slopes / down-slope sweep on steep hills)
                    Vector3 axisUp = Vector3.Normalize(Vector3.Lerp(up, surfNormal, Math.Clamp(species.AlignToSlope, 0f, 1f)));
                    Quaternion align = FromToRotation(Vector3.UnitY, axisUp);
                    Quaternion rot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axisUp, yaw) * align);

                    // Embed slightly below terrain surface so roots/boulders never float on slopes
                    var finalPos = planetLocalPos - dir * (species.SinkMeters * scale);

                    // 5. Ecological foliage color response (fresh bright saplings, rich dark valley shade, warm dry ridges)
                    float brightVar = 0.87f + 0.26f * Rand01(Mix64(h1, 17u, 31u, 53u, 71u, 97u));
                    float warmVar = 0.94f + 0.12f * Rand01(Mix64(h1, 13u, 29u, 47u, 67u, 89u));
                    if (species.Category == FoliageCategory.Rock && altAboveSea < 2.2f)
                    {
                        brightVar *= 0.62f + 0.38f * Math.Clamp((altAboveSea + 0.4f) / 2.6f, 0f, 1f); // wet darkened surf boulders
                    }
                    else if (species.Category != FoliageCategory.Rock)
                    {
                        if (isSapling)
                        {
                            brightVar *= 1.07f; // young sunlit foliage is fresher & slightly brighter
                            warmVar *= 1.03f;
                        }
                        else if (site.StandCanopy > 0.62f && site.CanopyGap < 0.25f)
                        {
                            brightVar *= 0.93f; // deep shaded forest interior has richer, deeper chlorophyll tones
                        }
                        // Dry ridges / high equator exposure shift subtly warmer; moist cool hollows shift slightly deeper green
                        warmVar *= 1f - site.Wetness * 0.045f + site.EquatorExposure * 0.035f + site.TreelineStress * 0.05f;
                    }

                    Vector4 biomeTint = entry?.Tint ?? Vector4.One;
                    var tint = new Vector4(
                        biomeTint.X * brightVar * warmVar,
                        biomeTint.Y * brightVar,
                        biomeTint.Z * brightVar / warmVar,
                        1f);
                    if (zoneEval.TintOverride.W > 0.001f)
                    {
                        float tw = zoneEval.TintOverride.W;
                        tint = new Vector4(
                            tint.X + (zoneEval.TintOverride.X - tint.X) * tw,
                            tint.Y + (zoneEval.TintOverride.Y - tint.Y) * tw,
                            tint.Z + (zoneEval.TintOverride.Z - tint.Z) * tw,
                            1f);
                    }

                    // Priority for self-thinning: boulders & tall veteran trees claim space first; smaller saplings yield!
                    float priority = stratum == FoliageStratum.Rock
                        ? 100f + scale * 10f
                        : scale * 10f + (isSapling ? -4f : 2f) + Rand01(h1 >> 11);

                    candidates.Add(new Candidate
                    {
                        Instance = new FoliageInstance(id, species.ID, finalPos, rot, scale, tint, windPhase),
                        Stratum = stratum,
                        CrownRadius = species.EffectiveCrownRadius * scale,
                        Priority = priority,
                        IsRock = stratum == FoliageStratum.Rock,
                        IsSapling = isSapling
                    });
                }
            }
        }

    ResolveCompetition:
        if (candidates.Count == 0) return results;

        // Deterministic priority-ordered self-thinning competition:
        // Dominants (boulders, veteran trees) claim their footprint first; rivals inside their crown-competition radius thin out!
        candidates.Sort(static (a, b) =>
        {
            int cmp = b.Priority.CompareTo(a.Priority);
            return cmp != 0 ? cmp : a.Instance.Id.Value.CompareTo(b.Instance.Id.Value);
        });

        // Keep accepted positions & competition radii in a compact local buffer (<= 192 items -> ~0.02 ms)
        var accepted = new List<(Vector3D<double> Pos, float Crown, bool IsRock, bool IsSapling)>(Math.Min(candidates.Count, maxCellInstances));
        for (int i = 0; i < candidates.Count && results.Count < maxCellInstances; i++)
        {
            var c = candidates[i];
            bool crowded = false;
            for (int j = 0; j < accepted.Count; j++)
            {
                var other = accepted[j];
                double dSq = (c.Instance.PlanetLocalPos - other.Pos).LengthSquared;
                float minDist;
                if (c.IsRock && other.IsRock)
                    minDist = (c.CrownRadius + other.Crown) * 0.45f; // boulders can cluster into natural rocky outcrops
                else if (c.IsRock || other.IsRock)
                    minDist = (c.CrownRadius + other.Crown) * 0.55f + 0.4f; // keep tree trunks cleanly outside boulders
                else if (isMacro)
                {
                    // -3/2 self-thinning crown competition: two canopy giants space out cleanly,
                    // while a small sapling can survive closer to a veteran parent outside its trunk core!
                    float factor = (c.IsSapling || other.IsSapling) ? 0.36f : 0.58f;
                    minDist = MathF.Max(1.6f, (c.CrownRadius + other.Crown) * factor);
                }
                else
                {
                    // Shrubs/understory allow natural thicket overlap while preventing exact double-stacking
                    minDist = (c.CrownRadius + other.Crown) * 0.32f;
                }

                if (dSq < (double)(minDist * minDist))
                {
                    crowded = true;
                    break;
                }
            }

            if (crowded) continue;
            // Always reserve the natural winner's crown space so felling/suppressing one tree
            // leaves a real clearing instead of popping a previously-crowded neighbor into existence.
            accepted.Add((c.Instance.PlanetLocalPos, c.CrownRadius, c.IsRock, c.IsSapling));
            if (overrides != null && overrides.IsSuppressed(c.Instance.Id)) continue;
            results.Add(c.Instance);
        }

        // Restore deterministic FoliageId order for consistent downstream iteration
        results.Sort(static (a, b) => a.Id.Value.CompareTo(b.Id.Value));
        return results;
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / MathF.Max(1e-5f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static bool MatchesTier(FoliageCategory cat, int tier)
        => tier == TierMacro
            ? cat is FoliageCategory.Tree or FoliageCategory.Rock
            : cat is FoliageCategory.Shrub or FoliageCategory.Grass;

    private static BiomePrototype NearestBiome(in GroundPoint point, IReadOnlyList<BiomePrototype> biomes)
    {
        const float Degrees = 150f;
        BiomePrototype best = biomes[0];
        float bestDist = float.MaxValue;
        for (int i = 0; i < biomes.Count; i++)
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

    private static BiomeFoliageEntry? FindEntry(BiomePrototype biome, string speciesId)
    {
        var list = biome.Foliage;
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i].Species, speciesId, StringComparison.OrdinalIgnoreCase))
                return list[i];
        return null;
    }

    private static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        float dot = Vector3.Dot(from, to);
        if (dot > 0.99999f) return Quaternion.Identity;
        if (dot < -0.99999f)
        {
            Vector3 ortho = MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, ortho)), MathF.PI);
        }
        Vector3 axis = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(axis.X, axis.Y, axis.Z, 1f + dot));
    }

    private static uint HashString(string s)
    {
        uint h = 2166136261u;
        for (int i = 0; i < s.Length; i++)
            h = (h ^ s[i]) * 16777619u;
        return h;
    }

    private static ulong Mix64(ulong a, uint b, uint c, uint d, uint e, uint f)
    {
        ulong x = a ^ ((ulong)b << 32) ^ c;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x ^= ((ulong)d << 27) ^ ((ulong)e << 11) ^ f;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    private static float Rand01(ulong bits) => (bits & 0x1FFFFFUL) / (float)0x200000;
}

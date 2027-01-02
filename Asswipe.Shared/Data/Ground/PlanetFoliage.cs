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
/// Pure, deterministic planetary foliage scatter engine shared by both Client (rendering + local colliders) and Server
/// (authoritative tree chopping/colliders). Uses two fixed CubeSphere grids:
/// <list type="bullet">
/// <item><b>Tier 0 (Macro — ~64 m cells)</b>: Trees &amp; Boulders (streamed out to impostor horizon ~1.5 km).</item>
/// <item><b>Tier 1 (Clutter — ~20 m cells)</b>: Shrubs &amp; Grass tufts (streamed within ~60 m).</item>
/// </list>
/// Because the grid levels depend only on planet radius and never change as terrain patches split, every tree keeps one
/// canonical <see cref="FoliageId"/> forever.
/// </summary>
public static class PlanetFoliage
{
    public const int TierMacro = 0;   // Trees & Rocks
    public const int TierClutter = 1; // Shrubs & Grass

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
        if (centerPt.Height < seaLevelMeters - 18.0 &&
            ground.HeightOf(CubeSphere.Direction(key.Side, uMin, vMin)) < seaLevelMeters - 10.0 &&
            ground.HeightOf(CubeSphere.Direction(key.Side, uMax, vMin)) < seaLevelMeters - 10.0 &&
            ground.HeightOf(CubeSphere.Direction(key.Side, uMin, vMax)) < seaLevelMeters - 10.0 &&
            ground.HeightOf(CubeSphere.Direction(key.Side, uMax, vMax)) < seaLevelMeters - 10.0)
            return results;

        double normalEps = Math.Max(0.75, cellWidth / 48.0) / ground.Radius;
        int slotCursor = 0;
        int maxCellInstances = key.Tier == TierMacro ? 192 : 160;

        for (int sIdx = 0; sIdx < orderedSpecies.Length && results.Count < maxCellInstances; sIdx++)
        {
            var species = speciesTable[orderedSpecies[sIdx]];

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

            // Jittered sub-grid (stratified Poisson-like blue noise) prevents overlapping trunks!
            double expectedCount = maxDensityHa * cellAreaHectares;
            int gridN = Math.Clamp((int)Math.Ceiling(Math.Sqrt(Math.Max(1.0, expectedCount))), 1, key.Tier == TierMacro ? 12 : 11);
            double maxGridCount = gridN * gridN;

            uint speciesHash = HashString(species.ID);

            for (int gy = 0; gy < gridN && results.Count < maxCellInstances; gy++)
            {
                for (int gx = 0; gx < gridN && results.Count < maxCellInstances; gx++)
                {
                    int slot = slotCursor++;
                    if (slot > FoliageId.MaxSlotsPerCell) return results;

                    ulong h0 = Mix64((uint)planetSeed, (uint)key.Tier, (uint)key.Side, (uint)key.X, (uint)key.Y, speciesHash ^ (uint)(gy * 31 + gx * 997));
                    float jx = 0.14f + 0.72f * Rand01(h0);
                    float jy = 0.14f + 0.72f * Rand01(h0 >> 21);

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
                    var zoneEval = anyZones ? zones.Evaluate(planetLocalPos, species.ID) : FoliageZoneSnapshot.ZoneEvaluation.Neutral;

                    float effectiveDensityHa = entry != null
                        ? entry.DensityPerHectare * zoneEval.DensityMultiplier + zoneEval.PromotedDensityPerHectare
                        : zoneEval.PromotedDensityPerHectare;

                    if (effectiveDensityHa <= 0.01f) continue;

                    // Smooth macro clumping noise carves natural clearings & dense forest groves
                    float clusterScale = entry?.ClusterScale ?? 140f;
                    float clusterThreshold = entry?.ClusterThreshold ?? 0.25f;
                    if (clusterScale > 1f && clusterThreshold > 0.01f && zoneEval.PromotedDensityPerHectare <= 0.01f)
                    {
                        float clump = GroundNoise.At(planetLocalPos / clusterScale, (uint)planetSeed ^ speciesHash ^ 0x51A7u) * 0.5f + 0.5f;
                        if (clump < clusterThreshold) continue;
                        // Boost slightly inside groves so average forest density matches DensityPerHectare
                        float groveBoost = Math.Clamp((clump - clusterThreshold) / MathF.Max(0.15f, 1f - clusterThreshold), 0.25f, 1.35f);
                        effectiveDensityHa *= groveBoost;
                    }

                    // Boost candidate density for rocky coastal talus boulders near sea level (flat beaches filtered after slope check)
                    bool coastalRockCandidate = species.Category == FoliageCategory.Rock && altAboveSea < 6.0f;
                    if (coastalRockCandidate) effectiveDensityHa *= 2.4f;

                    // Acceptance probability against stratified grid capacity (reject before expensive normal probes!)
                    float prob = (float)Math.Clamp((effectiveDensityHa * cellAreaHectares) / maxGridCount, 0.0, 1.0);
                    float roll = Rand01(h0 >> 42);
                    if (roll > prob) continue;

                    // Analytical terrain surface normal via 2 orthogonal tangent probes on the sphere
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
                    //  - Keep non-palm trees & bushes off gentle sandy beaches (< 3.0 m above sea level)
                    //  - Keep flat sandy swash beaches clean of boulders while clustering talus boulders at steep cliff bases
                    if (altAboveSea < 3.0f && slopeDot > 0.91f && species.Category is FoliageCategory.Tree or FoliageCategory.Shrub &&
                        !string.Equals(species.ID, "PalmTree", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (coastalRockCandidate && slopeDot > 0.92f && (altAboveSea < 1.5f || roll > prob / 2.4f))
                        continue;

                    var id = FoliageId.Create(planetSeed, key.Tier, key.Side, key.X, key.Y, slot);
                    if (overrides != null && overrides.IsSuppressed(id)) continue;

                    ulong h1 = Mix64(h0 ^ (uint)zoneEval.SeedOffset, speciesHash, (uint)slot, 0xA511E9B3u, 0x63D83595u, 0x9E3779B9u);

                    // Scale + subtle per-instance color variation
                    float scaleT = Rand01(h1);
                    float scale = (species.MinScale + (species.MaxScale - species.MinScale) * scaleT) * zoneEval.ScaleMultiplier;
                    float yaw = Rand01(h1 >> 21) * MathF.Tau;
                    float windPhase = Rand01(h1 >> 42) * MathF.Tau;

                    // Blend vertical axis between planet up (trees grow straight up) and terrain normal (grass/boulders hug slopes)
                    Vector3 axisUp = Vector3.Normalize(Vector3.Lerp(up, surfNormal, Math.Clamp(species.AlignToSlope, 0f, 1f)));
                    Quaternion align = FromToRotation(Vector3.UnitY, axisUp);
                    Quaternion rot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axisUp, yaw) * align);

                    // Embed slightly below terrain surface so roots/boulders never float on slopes
                    var finalPos = planetLocalPos - dir * (species.SinkMeters * scale);

                    // Per-instance natural hue/brightness variation (semi-realistic forest variety)
                    float brightVar = 0.86f + 0.28f * Rand01(Mix64(h1, 17u, 31u, 53u, 71u, 97u));
                    if (species.Category == FoliageCategory.Rock && altAboveSea < 2.2f)
                        brightVar *= 0.62f + 0.38f * Math.Clamp((altAboveSea + 0.4f) / 2.6f, 0f, 1f); // wet darkened sea-stack / surf boulders
                    float warmVar = 0.94f + 0.12f * Rand01(Mix64(h1, 13u, 29u, 47u, 67u, 89u));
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

                    results.Add(new FoliageInstance(id, species.ID, finalPos, rot, scale, tint, windPhase));
                }
            }
        }

        return results;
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

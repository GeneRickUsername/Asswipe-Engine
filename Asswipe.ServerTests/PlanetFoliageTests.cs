using System.Numerics;
using Asswipe.Shared.Components.Ground;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Ground;
using Asswipe.Shared.Prototypes.Nature;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>
/// Verifies planetary foliage species prototypes, biome scatter rules, deterministic 64-bit FoliageIds,
/// sparse FoliageOverrideStore suppression, and authorable FoliageZone clearings, promotions, and priorities.
/// </summary>
public sealed class PlanetFoliageTests
{
    private static string PrototypesPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "Assets", "Prototypes");
            if (Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(AppContext.BaseDirectory, "Assets", "Prototypes");
    }

    [Fact]
    public void FoliagePrototypesAndZoneEntity_LoadCleanlyFromYaml()
    {
        using var core = new Core(server: true);
        core.Initialize(PrototypesPath());

        var species = core.PrototypeManager.EnumeratePrototypes<FoliageSpeciesPrototype>().ToDictionary(s => s.ID);
        Assert.Contains("OakTree", species.Keys);
        Assert.Contains("PineTree", species.Keys);
        Assert.Contains("PalmTree", species.Keys);
        Assert.Contains("AcaciaTree", species.Keys);
        Assert.Contains("ForestBush", species.Keys);
        Assert.Contains("MeadowGrass", species.Keys);
        Assert.Contains("RockBoulder", species.Keys);

        // Verify separated texture overrides & rock Silhouette POM config
        Assert.False(string.IsNullOrWhiteSpace(species["OakTree"].BarkAlbedoPath));
        Assert.False(string.IsNullOrWhiteSpace(species["OakTree"].LeafAlbedoPath));
        Assert.True(species["RockBoulder"].SilhouettePom);
        Assert.True(species["RockBoulder"].PomDepth > 0.05f);

        // Verify authorable FoliageZone entity prototype spawns with FoliageZoneComponent
        Assert.True(core.PrototypeManager.HasEntityPrototype("FoliageZone"));
        var zoneEntity = core.PrototypeManager.SpawnFromPrototype("FoliageZone");
        Assert.True(core.World.Has<FoliageZoneComponent>(zoneEntity));

        // Verify temperate_forest biome carries scatter rules
        var forest = core.PrototypeManager.Index<BiomePrototype>("temperate_forest");
        Assert.NotEmpty(forest.Foliage);
    }

    [Fact]
    public void FoliageId_BitPackingRoundTripsDeterministically()
    {
        var a = FoliageId.Create(planetSeed: 42, tier: 1, side: 4, cellX: 1234, cellY: 5678, slot: 321);
        var b = FoliageId.Create(planetSeed: 42, tier: 1, side: 4, cellX: 1234, cellY: 5678, slot: 321);
        var c = FoliageId.Create(planetSeed: 42, tier: 1, side: 4, cellX: 1234, cellY: 5678, slot: 322);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.True(a.IsValid);
        Assert.Equal(1, a.Tier);
        Assert.Equal(4, a.Side);
        Assert.Equal(1234, a.CellX);
        Assert.Equal(5678, a.CellY);
        Assert.Equal(321, a.Slot);
    }

    [Fact]
    public void ScatterCell_IsDeterministicAndRespectsOverridesAndZones()
    {
        var rules = new GroundRulesPrototype();
        var ground = new PlanetGround(radius: 1500.0, relief: 120f, seaLevel: 0.0f, plates: 8, cells: 24, seed: 1337, rules);

        var oak = new FoliageSpeciesPrototype
        {
            ID = "OakTree",
            Category = FoliageCategory.Tree,
            MinAltitude = -500f,
            MaxAltitude = 2000f,
            MinSlopeDot = 0.0f
        };
        var palm = new FoliageSpeciesPrototype
        {
            ID = "PalmTree",
            Category = FoliageCategory.Tree,
            MinAltitude = -500f,
            MaxAltitude = 2000f,
            MinSlopeDot = 0.0f
        };

        var forestBiome = new BiomePrototype
        {
            ID = "test_forest",
            Precipitation = 0.5f,
            Temperature = 20f,
            Foliage =
            [
                new BiomeFoliageEntry { Species = "OakTree", DensityPerHectare = 180f, ClusterScale = 0f, ClusterThreshold = 0f }
            ]
        };

        var biomes = new[] { forestBiome };
        var speciesDict = new Dictionary<string, FoliageSpeciesPrototype> { ["OakTree"] = oak, ["PalmTree"] = palm };
        var key = new FoliageCellKey(PlanetFoliage.TierMacro, Side: 2, X: 8, Y: 8);

        // 1. Deterministic scatter produces identical IDs and positions
        var run1 = PlanetFoliage.ScatterCell(ground, 1337, 120f, 0f, biomes, speciesDict, key, FoliageZoneSnapshot.Empty);
        var run2 = PlanetFoliage.ScatterCell(ground, 1337, 120f, 0f, biomes, speciesDict, key, FoliageZoneSnapshot.Empty);
        Assert.NotEmpty(run1);
        Assert.Equal(run1.Count, run2.Count);
        for (int i = 0; i < run1.Count; i++)
        {
            Assert.Equal(run1[i].Id, run2[i].Id);
            Assert.Equal(run1[i].PlanetLocalPos, run2[i].PlanetLocalPos);
            Assert.Equal("OakTree", run1[i].SpeciesId);
        }

        // 2. FoliageOverrideStore removes a felled tree cleanly without touching neighbors
        var overrides = new FoliageOverrideStore();
        int verBefore = overrides.Version;
        var removedId = run1[0].Id;
        overrides.MarkFelled(removedId, tick: 100);
        Assert.True(overrides.Version > verBefore);
        var afterFell = PlanetFoliage.ScatterCell(ground, 1337, 120f, 0f, biomes, speciesDict, key, FoliageZoneSnapshot.Empty, overrides);
        Assert.Equal(run1.Count - 1, afterFell.Count);
        Assert.DoesNotContain(afterFell, x => x.Id == removedId);

        // 3. Clearing zone covering the entire cell wipes all trees cleanly
        var cellCenter = PlanetFoliage.CellCenterOnSphere(ground, key);
        var clearing = new FoliageZoneSnapshot(new[]
        {
            new FoliageZoneSnapshot.ZoneEntry(
                FoliageZoneShape.Sphere, cellCenter, Quaternion.Identity, radius: 300f, halfExtents: new Vector3(300f),
                falloff: 10f, priority: 10, densityMultiplier: 0f, scaleMultiplier: 1f,
                promoteSpecies: null, promotedDensityPerHectare: 0f, excludeSpecies: null,
                seedOffset: 0, tintOverride: Vector4.Zero)
        }, fingerprint: 1);
        var cleared = PlanetFoliage.ScatterCell(ground, 1337, 120f, 0f, biomes, speciesDict, key, clearing);
        Assert.Empty(cleared);

        // 4. Promotion zone injects PalmTree outside its biome, while excluding OakTree
        var oasis = new FoliageZoneSnapshot(new[]
        {
            new FoliageZoneSnapshot.ZoneEntry(
                FoliageZoneShape.Sphere, cellCenter, Quaternion.Identity, radius: 300f, halfExtents: new Vector3(300f),
                falloff: 5f, priority: 5, densityMultiplier: 1f, scaleMultiplier: 1.5f,
                promoteSpecies: ["PalmTree"], promotedDensityPerHectare: 220f, excludeSpecies: ["OakTree"],
                seedOffset: 7, tintOverride: Vector4.Zero)
        }, fingerprint: 2);
        var promoted = PlanetFoliage.ScatterCell(ground, 1337, 120f, 0f, biomes, speciesDict, key, oasis);
        Assert.NotEmpty(promoted);
        Assert.All(promoted, inst => Assert.Equal("PalmTree", inst.SpeciesId));

        // 5. Higher-priority clearing overrides lower-priority grove!
        var priorityZones = new FoliageZoneSnapshot(new[]
        {
            new FoliageZoneSnapshot.ZoneEntry(
                FoliageZoneShape.Sphere, cellCenter, Quaternion.Identity, radius: 300f, halfExtents: new Vector3(300f),
                falloff: 5f, priority: 1, densityMultiplier: 2.5f, scaleMultiplier: 1f,
                promoteSpecies: ["PalmTree"], promotedDensityPerHectare: 200f, excludeSpecies: null,
                seedOffset: 0, tintOverride: Vector4.Zero),
            new FoliageZoneSnapshot.ZoneEntry(
                FoliageZoneShape.Sphere, cellCenter, Quaternion.Identity, radius: 300f, halfExtents: new Vector3(300f),
                falloff: 5f, priority: 20, densityMultiplier: 0f, scaleMultiplier: 1f,
                promoteSpecies: null, promotedDensityPerHectare: 0f, excludeSpecies: null,
                seedOffset: 0, tintOverride: Vector4.Zero)
        }, fingerprint: 3);
        var overridden = PlanetFoliage.ScatterCell(ground, 1337, 120f, 0f, biomes, speciesDict, key, priorityZones);
        Assert.Empty(overridden);
    }

    [Fact]
    public void ForestEcology_SelfThinningPreventsTrunkOverlapsAndMicroSiteCouplesTopography()
    {
        var rules = new GroundRulesPrototype();
        var ground = new PlanetGround(radius: 1500.0, relief: 120f, seaLevel: 0.0f, plates: 8, cells: 24, seed: 4242, rules);

        var oak = new FoliageSpeciesPrototype
        {
            ID = "OakTree",
            Category = FoliageCategory.Tree,
            Stratum = FoliageStratum.Canopy,
            CrownRadius = 3.8f,
            CohortSpread = 0.70f,
            MinAltitude = -500f,
            MaxAltitude = 2000f,
            MinSlopeDot = 0.0f
        };
        var rock = new FoliageSpeciesPrototype
        {
            ID = "RockBoulder",
            Category = FoliageCategory.Rock,
            Stratum = FoliageStratum.Rock,
            CrownRadius = 1.4f,
            MinAltitude = -500f,
            MaxAltitude = 2000f,
            MinSlopeDot = 0.0f
        };

        var denseForest = new BiomePrototype
        {
            ID = "dense_test_forest",
            Precipitation = 0.75f,
            Temperature = 15f,
            Foliage =
            [
                new BiomeFoliageEntry { Species = "OakTree", DensityPerHectare = 260f, ClusterScale = 0f, ClusterThreshold = 0f },
                new BiomeFoliageEntry { Species = "RockBoulder", DensityPerHectare = 35f, ClusterScale = 0f, ClusterThreshold = 0f }
            ]
        };

        var biomes = new[] { denseForest };
        var speciesDict = new Dictionary<string, FoliageSpeciesPrototype> { ["OakTree"] = oak, ["RockBoulder"] = rock };
        var key = new FoliageCellKey(PlanetFoliage.TierMacro, Side: 2, X: 8, Y: 8);

        var scattered = PlanetFoliage.ScatterCell(ground, 4242, 120f, 0f, biomes, speciesDict, key, FoliageZoneSnapshot.Empty);
        var trees = scattered.Where(i => i.SpeciesId == "OakTree").ToList();
        Assert.True(trees.Count >= 6, $"Expected a healthy self-thinned stand, got {trees.Count}");

        // 1. Self-thinning guarantees no two tree trunks overlap (< 1.55 m)
        for (int i = 0; i < trees.Count; i++)
        {
            for (int j = i + 1; j < trees.Count; j++)
            {
                double dist = (trees[i].PlanetLocalPos - trees[j].PlanetLocalPos).Length;
                Assert.True(dist >= 1.55, $"Self-thinning failed: trees {i} & {j} only {dist:F2} m apart");
            }
        }

        // 2. Multi-cohort age structure produces real vertical stratification (saplings & canopy/veterans)
        float minScale = trees.Min(t => t.Scale);
        float maxScale = trees.Max(t => t.Scale);
        Assert.True(maxScale - minScale >= 0.25f, $"Expected multi-cohort scale spread, got {minScale:F2}..{maxScale:F2}");

        // 3. EvaluateMicroSite responds deterministically to terrain concavity (wet valley vs dry ridge) and treeline altitude
        var pos = new Vector3D<double>(0, 1500, 0);
        var up = Vector3.UnitY;
        var valleySite = PlanetFoliage.EvaluateMicroSite(pos, up, up, 1.0f, laplacianMeters: +1.5f, altAboveSea: 30f, minAlt: 0f, maxAlt: 300f, planetSeed: 4242);
        var ridgeSite  = PlanetFoliage.EvaluateMicroSite(pos, up, up, 1.0f, laplacianMeters: -1.5f, altAboveSea: 30f, minAlt: 0f, maxAlt: 300f, planetSeed: 4242);
        var alpineSite = PlanetFoliage.EvaluateMicroSite(pos, up, up, 1.0f, laplacianMeters: 0.0f, altAboveSea: 295f, minAlt: 0f, maxAlt: 300f, planetSeed: 4242);

        Assert.True(valleySite.Wetness > ridgeSite.Wetness + 0.5f, $"Valley wetness ({valleySite.Wetness:F2}) should exceed ridge ({ridgeSite.Wetness:F2})");
        Assert.True(alpineSite.TreelineStress > 0.9f, $"Alpine treeline stress should approach 1.0, got {alpineSite.TreelineStress:F2}");
        Assert.True(valleySite.TreelineStress < 0.05f, $"Lowland treeline stress should be near 0, got {valleySite.TreelineStress:F2}");

        // 4. Verify ecological traits load cleanly from FoliageSpecies.yml
        using var core = new Core(server: true);
        core.Initialize(PrototypesPath());
        var loadedOak = core.PrototypeManager.Index<FoliageSpeciesPrototype>("OakTree");
        var loadedBush = core.PrototypeManager.Index<FoliageSpeciesPrototype>("ForestBush");
        Assert.Equal(FoliageStratum.Canopy, loadedOak.EffectiveStratum);
        Assert.True(loadedOak.CrownRadius >= 3.0f);
        Assert.Equal(FoliageStratum.Shrub, loadedBush.EffectiveStratum);
        Assert.True(loadedBush.EdgeAffinity >= 0.6f);
    }

    [Fact]
    public void RoadAndBuildingClearings_ExcludeByCategoryRespectCrownAndTaperGradually()
    {
        var rules = new GroundRulesPrototype();
        var ground = new PlanetGround(radius: 1500.0, relief: 120f, seaLevel: 0.0f, plates: 8, cells: 24, seed: 7777, rules);

        // Brand-new custom Plant Editor tree species (not hardcoded anywhere!)
        var customBirch = new FoliageSpeciesPrototype
        {
            ID = "PlantEditorBirch",
            Category = FoliageCategory.Tree,
            Stratum = FoliageStratum.Canopy,
            CrownRadius = 4.0f,
            CohortSpread = 0.65f,
            MinAltitude = -500f,
            MaxAltitude = 2000f,
            MinSlopeDot = 0.0f
        };
        var biome = new BiomePrototype
        {
            ID = "birch_woodland",
            Precipitation = 0.7f,
            Temperature = 15f,
            Foliage = [new BiomeFoliageEntry { Species = "PlantEditorBirch", DensityPerHectare = 220f, ClusterScale = 0f, ClusterThreshold = 0f }]
        };

        var biomes = new[] { biome };
        var speciesDict = new Dictionary<string, FoliageSpeciesPrototype> { ["PlantEditorBirch"] = customBirch };
        var key = new FoliageCellKey(PlanetFoliage.TierMacro, Side: 2, X: 8, Y: 8);
        var centerDir = Vector3D.Normalize(PlanetFoliage.CellCenterOnSphere(ground, key));
        var roadCenter = centerDir * (ground.Radius + ground.HeightOf(centerDir));

        // 1. Category token "@Tree" excludes future Plant Editor trees while leaving grass untouched (DensityMultiplier == 1)
        var roadCorridor = new FoliageZoneSnapshot(new[]
        {
            new FoliageZoneSnapshot.ZoneEntry(
                FoliageZoneShape.Sphere, roadCenter, Quaternion.Identity, radius: 10f, halfExtents: new Vector3(10f),
                falloff: 12f, priority: 10, densityMultiplier: 1f, scaleMultiplier: 1f,
                promoteSpecies: null, promotedDensityPerHectare: 0f, excludeSpecies: ["@Tree", "@Rock"],
                seedOffset: 0, tintOverride: Vector4.Zero)
        }, fingerprint: 99);

        var treeAtRoad = roadCorridor.Evaluate(roadCenter, "PlantEditorBirch", FoliageCategory.Tree, crownClearance: 2.2f);
        var grassAtRoad = roadCorridor.Evaluate(roadCenter, "MeadowGrass", FoliageCategory.Grass, crownClearance: 0f);
        Assert.Equal(0f, treeAtRoad.DensityMultiplier);
        Assert.Equal(1f, grassAtRoad.DensityMultiplier);

        // 2. Hard cut + crown clearance: ZERO custom trees inside radius + crownClearance (~12.2 m) of road center
        var scattered = PlanetFoliage.ScatterCell(ground, 7777, 120f, 0f, biomes, speciesDict, key, roadCorridor);
        Assert.NotEmpty(scattered);
        foreach (var inst in scattered)
        {
            double dist = (inst.PlanetLocalPos - roadCenter).Length;
            Assert.True(dist >= 12.1, $"Tree spawned too close to road center (dist={dist:F2} m, expected >= 12.2 m with crown clearance)");
        }

        // 3. Gradual cutback: edge margin (w in 0..1) evaluates smoothly between 0 and 1
        var tangent = Vector3D.Normalize(Vector3D.Cross(centerDir, Math.Abs(centerDir.Y) < 0.9 ? new Vector3D<double>(0, 1, 0) : new Vector3D<double>(1, 0, 0)));
        var midMarginPos = roadCenter + tangent * 17.5; // 5.3 m into the 12 m falloff band (past 10 + 2.2 crown clearance)
        var marginEval = roadCorridor.Evaluate(midMarginPos, "PlantEditorBirch", FoliageCategory.Tree, crownClearance: 2.2f);
        Assert.InRange(marginEval.DensityMultiplier, 0.15f, 0.85f);
    }
}

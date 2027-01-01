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
}

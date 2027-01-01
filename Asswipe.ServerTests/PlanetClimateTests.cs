using System.Diagnostics;
using System.Numerics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Ground;
using Asswipe.Shared.Prototypes.Space;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>
/// Verifies space-driven deterministic planetary climate generation (multi-star Keplerian insolation, scale invariance,
/// axial obliquity, tidal locking, retrograde wind reversal, greenhouse/airless regimes), climate-coupled basin hydrology
/// (dry sub-sea-level desert depressions &amp; elevated above-sea-level highland lakes), and build/query performance.
/// </summary>
public sealed class PlanetClimateTests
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

    private static (float Height, float Rugged) FlatOceanHalfLand(Vector3D<double> dir)
    {
        // Western hemisphere ocean (0 m), eastern hemisphere gentle continent (50 m)
        float h = dir.X > 0.0 ? 55f : 15f;
        return (h, 0.1f);
    }

    [Fact]
    public void SolarSystemClimate_IsDeterministicAndScaleInvariantAcrossSolTwinAndSimple()
    {
        using var core = new Core(server: true);
        core.Initialize(PrototypesPath());

        var sol = new SolarSystem(core.PrototypeManager.Index<SolarSystemPrototype>("Sol"));
        var twin = new SolarSystem(core.PrototypeManager.Index<SolarSystemPrototype>("Twin"));
        var simple = new SolarSystem(core.PrototypeManager.Index<SolarSystemPrototype>("Simple"));

        var earthAir = new AtmosphereComponent(); // 101.325 kPa N2/O2

        var earthInputsA = ClimateInputs.FromSolarSystem(sol, sol.IndexOf("Earth"), earthAir, 0.4f);
        var earthInputsB = ClimateInputs.FromSolarSystem(sol, sol.IndexOf("Earth"), earthAir, 0.4f);
        Assert.Equal(earthInputsA.Fingerprint, earthInputsB.Fingerprint);

        var earthA = new PlanetClimate(earthInputsA, FlatOceanHalfLand, relief: 100f, waterAmount: 0.4f, seed: 24);
        var earthB = new PlanetClimate(earthInputsB, FlatOceanHalfLand, relief: 100f, waterAmount: 0.4f, seed: 24);
        Assert.Equal(earthA.MeanInsolationWm2, earthB.MeanInsolationWm2);
        Assert.Equal(earthA.MeanTemperatureC, earthB.MeanTemperatureC);
        Assert.Equal(earthA.MeanRain, earthB.MeanRain);

        // Scale invariance: Earth at 149.6M km from 695,700 km Sun vs Simple Planet at 5,000 km from 23 km Sun
        // Annual global mean insolation is S0 / 4 (~340 W/m^2)!
        var simpleInputs = ClimateInputs.FromSolarSystem(simple, simple.IndexOf("Planet"), earthAir, 0.4f);
        var simpleClimate = new PlanetClimate(simpleInputs, FlatOceanHalfLand, relief: 100f, waterAmount: 0.4f, seed: 24);
        Assert.InRange(earthA.MeanInsolationWm2, 315.0, 370.0);
        Assert.InRange(simpleClimate.MeanInsolationWm2, 310.0, 365.0);
        Assert.InRange(earthA.MeanTemperatureC, 4f, 26f);
        Assert.InRange(simpleClimate.MeanTemperatureC, 4f, 26f);

        // Binary star system (Twin: FirstSun + orange SecondSun) warms Home more than Simple's single sun!
        var twinInputs = ClimateInputs.FromSolarSystem(twin, twin.IndexOf("Home"), earthAir, 0.4f);
        var twinClimate = new PlanetClimate(twinInputs, FlatOceanHalfLand, relief: 100f, waterAmount: 0.4f, seed: 24);
        Assert.True(twinClimate.MeanInsolationWm2 > simpleClimate.MeanInsolationWm2 + 12.0,
            $"Expected binary Twin Home ({twinClimate.MeanInsolationWm2:F1} W/m²) > single-star Simple ({simpleClimate.MeanInsolationWm2:F1} W/m²)");
    }

    [Fact]
    public void SolarSystemClimate_RespondsToDistanceObliquityAirlessnessAndRetrogradeSpin()
    {
        using var core = new Core(server: true);
        core.Initialize(PrototypesPath());
        var sol = new SolarSystem(core.PrototypeManager.Index<SolarSystemPrototype>("Sol"));
        var twin = new SolarSystem(core.PrototypeManager.Index<SolarSystemPrototype>("Twin"));

        var earthAir = new AtmosphereComponent();
        var marsAir = new AtmosphereComponent { SurfacePressure = 0.6f, Gases = new() { ["CarbonDioxide"] = 0.95f } };

        var mercury = new PlanetClimate(ClimateInputs.FromSolarSystem(sol, sol.IndexOf("Mercury"), null, 0f), FlatOceanHalfLand, 100f, 0f, 1);
        var earth   = new PlanetClimate(ClimateInputs.FromSolarSystem(sol, sol.IndexOf("Earth"), earthAir, 0.4f), FlatOceanHalfLand, 100f, 0.4f, 2);
        var mars    = new PlanetClimate(ClimateInputs.FromSolarSystem(sol, sol.IndexOf("Mars"), marsAir, 0f), FlatOceanHalfLand, 100f, 0f, 3);
        var uranus  = new PlanetClimate(ClimateInputs.FromSolarSystem(sol, sol.IndexOf("Uranus"), earthAir, 0.4f), FlatOceanHalfLand, 100f, 0.4f, 4);

        // Distance from sun strictly orders insolation & temperature
        Assert.True(mercury.MeanInsolationWm2 > earth.MeanInsolationWm2 * 4.0);
        Assert.True(earth.MeanInsolationWm2 > mars.MeanInsolationWm2 * 1.8);
        Assert.True(mars.MeanInsolationWm2 > uranus.MeanInsolationWm2 * 50.0);
        Assert.True(mercury.MeanTemperatureC > earth.MeanTemperatureC);
        Assert.True(earth.MeanTemperatureC > mars.MeanTemperatureC);
        Assert.True(mars.MeanTemperatureC > uranus.MeanTemperatureC);

        // High obliquity (Uranus tilt = 82.23°): poles receive MORE annual sunlight than the equator!
        float uranusPoleInsol = uranus.InsolationAt(Vector3D<double>.UnitY);
        float uranusEqInsol = uranus.InsolationAt(Vector3D<double>.UnitX);
        Assert.True(uranusPoleInsol > uranusEqInsol * 1.25f,
            $"Expected Uranus pole insolation ({uranusPoleInsol:F3}) > equator ({uranusEqInsol:F3})");

        // Airless moon (NearMoon): zero precipitation and zero greenhouse warming
        var nearMoon = new PlanetClimate(ClimateInputs.FromSolarSystem(twin, twin.IndexOf("NearMoon"), null, 0f), FlatOceanHalfLand, 25f, 0f, 7);
        Assert.Equal(0f, nearMoon.MeanRain);
        Assert.Equal(0f, nearMoon.GreenhouseDeltaK);
        nearMoon.Sample(Vector3D<double>.UnitX, 10f, 0.2f, out float moonRain, out _, out _);
        Assert.Equal(0f, moonRain);

        // Retrograde vs prograde spin flips zonal prevailing winds!
        var progradeProto = new SolarSystemPrototype
        {
            ID = "SpinTest",
            Bodies =
            [
                new SkyBody { Id = "Sun", Radius = 23, Mu = 3807.8, Color = new Vector3(1f, 0.96f, 0.90f), Star = true },
                new SkyBody { Id = "Pro", Around = "Sun", Radius = 3, Mu = 0.088, Distance = 5000, Turn = 24, Tilt = 15 },
                new SkyBody { Id = "Retro", Around = "Sun", Radius = 3, Mu = 0.088, Distance = 5000, Turn = -24, Tilt = 15 }
            ]
        };
        var spinSys = new SolarSystem(progradeProto);
        var pro = new PlanetClimate(ClimateInputs.FromSolarSystem(spinSys, 1, earthAir, 0.4f), FlatOceanHalfLand, 100f, 0.4f, 5);
        var retro = new PlanetClimate(ClimateInputs.FromSolarSystem(spinSys, 2, earthAir, 0.4f), FlatOceanHalfLand, 100f, 0.4f, 5);

        var midLatDir = Vector3D.Normalize(new Vector3D<double>(0.7, 0.71, 0.0)); // ~45°N westerlies
        Vector3 wPro = pro.PrevailingWindAt(midLatDir);
        Vector3 wRetro = retro.PrevailingWindAt(midLatDir);
        // East unit vector at (+X, +Y, 0) is +Z
        Assert.True(wPro.Z * wRetro.Z < -0.1f, $"Expected opposite zonal wind directions: pro.Z={wPro.Z:F3}, retro.Z={wRetro.Z:F3}");
    }

    [Fact]
    public void TidallyLockedPlanet_FormsHotSubstellarDayAndFrigidAntistellarNight()
    {
        var eyeballProto = new SolarSystemPrototype
        {
            ID = "Eyeball",
            Bodies =
            [
                new SkyBody { Id = "RedStar", Radius = 18, Mu = 2200, Color = new Vector3(1f, 0.45f, 0.22f), Star = true, Temperature = 3600 },
                new SkyBody { Id = "Locked", Around = "RedStar", Radius = 3, Mu = 0.088, Distance = 1800, Turn = 0, Tilt = 0 }
            ]
        };
        var sys = new SolarSystem(eyeballProto);
        var air = new AtmosphereComponent();
        var inputs = ClimateInputs.FromSolarSystem(sys, 1, air, 0.4f);
        Assert.True(inputs.TidallyLockedToStar);

        var climate = new PlanetClimate(inputs, FlatOceanHalfLand, 100f, 0.4f, 99);
        // Substellar hemisphere (+X faces star when Turn = 0, Facing = 0) vs antistellar nightside (-X)
        float subInsol = climate.InsolationAt(Vector3D<double>.UnitX);
        float antiInsol = climate.InsolationAt(-Vector3D<double>.UnitX);
        float subTemp = climate.TemperatureCelsiusAt(Vector3D<double>.UnitX, 40f);
        float antiTemp = climate.TemperatureCelsiusAt(-Vector3D<double>.UnitX, 40f);

        Assert.True(subInsol > 500f && antiInsol < 5f, $"Expected substellar insolation ({subInsol:F1}) >> nightside ({antiInsol:F1})");
        Assert.True(subTemp > antiTemp + 40f, $"Expected eyeball temperature contrast: substellar {subTemp:F1}°C vs nightside {antiTemp:F1}°C");
    }

    [Fact]
    public void BasinHydrology_SupportsDrySubSeaLevelDesertsAndElevatedHighlandLakes()
    {
        // Construct a synthetic planet topography with:
        //  1. Global western ocean (X < -0.1, elev = 10 m, below seaLevel = 40 m)
        //  2. Huge hot continental interior (X >= -0.1, elev = 65 m)
        //  3. Landlocked sub-sea-level arid depression in the leeward subtropical dry belt (~27°N, lon ~-36°) dropping to 18 m (< sea!)
        //  4. Closed highland bowl on the windward equatorial east coast (~1°N, lon ~+75°, fed by westward trade winds off the ocean!) with floor 52 m & rim 80 m (> sea!)
        var dryBasinDir = Vector3D.Normalize(new Vector3D<double>(0.72, 0.45, -0.52)); // ~27°N leeward subtropical desert belt
        var wetBowlDir  = Vector3D.Normalize(new Vector3D<double>(0.25, 0.02,  0.96)); // ~1°N windward equatorial trade-wind highland bowl

        (float Height, float Rugged) SynthWorld(Vector3D<double> dir)
        {
            if (dir.X < -0.15) return (10f + (float)((dir.X + 1.0) * 28.0), 0.05f); // Sloping global ocean shelf (10..34 m)

            float h = 68f; // Continental plateau above sea level
            // 1. Carve landlocked sub-sea-level desert depression (radius ~14° on sphere) behind a high mountain rim
            double dDry = Math.Acos(Math.Clamp(Vector3D.Dot(dir, dryBasinDir), -1.0, 1.0));
            if (dDry < 0.24)
            {
                float t = (float)(dDry / 0.24);
                h = 18f + (78f - 18f) * t * t; // floor at 18 m (22 m BELOW global sea level 40 m!), rim at 78 m!
            }
            else if (dDry < 0.34)
            {
                h = 84f; // Encircling arid mountain rim creating rain shadow + disconnecting from ocean
            }

            // 2. Carve closed humid highland basin ABOVE sea level (floor at 52 m, rim at 78 m)
            double dWet = Math.Acos(Math.Clamp(Vector3D.Dot(dir, wetBowlDir), -1.0, 1.0));
            if (dWet < 0.22)
            {
                float t = (float)(dWet / 0.22);
                h = 52f + (78f - 52f) * t * t; // floor at 52 m (12 m ABOVE global sea level!), spillway at ~76 m
            }
            else if (dWet < 0.30)
            {
                h = 80f;
            }
            return (h, 0.2f);
        }

        // Slightly warm Earth-like star so the subtropical depression is strongly arid while the equatorial bowl is very humid
        var inputs = new ClimateInputs
        {
            FallbackFluxWm2 = 1480.0,
            TiltDegrees = 18.0,
            TurnHours = 24.0,
            SurfacePressureKpa = 101.325f,
            WaterLevelRatio = 0.42f,
            HasAtmosphere = true
        };

        var climate = new PlanetClimate(inputs, SynthWorld, relief: 100f, waterAmount: 0.42f, seed: 42);
        float sea = climate.ResolvedSeaMeters;

        // Global ocean is submerged at resolved sea level
        var oceanDir = new Vector3D<double>(-1.0, 0.0, 0.0);
        Assert.Equal(sea, climate.WaterLevelAt(oceanDir), precision: 1);
        Assert.True(climate.WaterDepthAt(oceanDir, 10f) > 20f);

        // Sub-sea-level arid depression MUST be dry even though floor (18 m) < resolved sea level!
        Assert.True(climate.DrySubSeaBasinCount >= 1, $"Expected >= 1 dry sub-sea-level basin, got {climate.DrySubSeaBasinCount}");
        Assert.True(float.IsNaN(climate.WaterLevelAt(dryBasinDir)), "Expected arid sub-sea-level basin to have NaN (dry) water level");
        Assert.True(climate.WaterDepthAt(dryBasinDir, 18f) <= -10f, "Expected arid sub-sea-level basin to have negative water depth");
        Assert.True(climate.EffectiveHeightForTerrainShader(dryBasinDir, 18f) > sea, "Dry sub-sea-level desert must render as dry land above sea level in terrain.frag");

        // Humid highland bowl MUST fill into an elevated lake/sea ABOVE resolved sea level!
        Assert.True(climate.ElevatedLakeBasinCount >= 1, $"Expected >= 1 elevated highland lake basin, got {climate.ElevatedLakeBasinCount}");
        float lakeLevel = climate.WaterLevelAt(wetBowlDir);
        Assert.False(float.IsNaN(lakeLevel));
        Assert.True(lakeLevel > sea + 5f, $"Expected highland lake level ({lakeLevel:F1} m) above resolved sea level ({sea:F1} m)");
        Assert.True(climate.WaterDepthAt(wetBowlDir, 52f) > 2f, $"Expected positive water depth in highland lake at 52 m (surface {lakeLevel:F1} m)");
    }

    [Fact]
    public void WaterPercentage_SpansBoneDryToFullSubmergedWaterworld()
    {
        var rules = new GroundRulesPrototype();
        var dryGround   = new PlanetGround(3000.0, 100f, seaLevel: 0.0f, plates: 12, cells: 300, seed: 24, rules: rules);
        var earthGround = new PlanetGround(3000.0, 100f, seaLevel: 0.4f, plates: 12, cells: 300, seed: 24, rules: rules);
        var oceanWorld  = new PlanetGround(3000.0, 100f, seaLevel: 1.0f, plates: 12, cells: 300, seed: 24, rules: rules);

        // 0% water -> bone-dry planet, zero ocean coverage, negative water depth everywhere
        Assert.False(dryGround.Climate.HasWater);
        Assert.Equal(0f, dryGround.Climate.OceanCoverageFraction);
        Assert.True(dryGround.WaterDepthAt(Vector3D<double>.UnitX) <= -10f);

        // 40% water -> realistic mix of ocean and dry continents (and Sky.yml's 55 m meadow stays lush grassland well above sea level!)
        Assert.True(earthGround.Climate.HasWater);
        Assert.InRange(earthGround.Climate.OceanCoverageFraction, 0.20f, 0.70f);
        Assert.True(earthGround.SeaLevelMeters < 46f, $"Expected 40% water Earth-like sea level < 46 m so Sky.yml's 55 m grassland stays green above the beach band, got {earthGround.SeaLevelMeters:F2} m");

        // Exact Sky.yml planet (plates=12, cells=500, seed=24, waterAmount=0.4, rotation=[50,0,0] -> spawn at 55 m)
        var skyGround = new PlanetGround(3000.0, 100f, seaLevel: 0.4f, plates: 12, cells: 500, seed: 24, rules: rules);
        Assert.True(skyGround.SeaLevelMeters < 46f, $"Expected Sky.yml sea level < 46 m, got {skyGround.SeaLevelMeters:F2} m");
        var skyRot = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 50f * MathF.PI / 180f);
        var skyUp = Vector3.Transform(Vector3.UnitY, Quaternion.Conjugate(skyRot));
        var skyDir = new Vector3D<double>(skyUp.X, skyUp.Y, skyUp.Z);
        float skyH = skyGround.HeightOf(skyDir);
        float skyWl = skyGround.WaterLevelAt(skyDir);
        float skyDepth = skyGround.WaterDepthAt(skyDir, skyH);
        Assert.True(skyDepth < -6f, $"Sky.yml spawn too close to sea! Sea={skyGround.SeaLevelMeters:F2} m, Height={skyH:F2} m, WaterLevel={skyWl:F2} m, Depth={skyDepth:F2} m, Lakes={skyGround.Climate.ElevatedLakeBasinCount}, DryBasins={skyGround.Climate.DrySubSeaBasinCount}, Coverage={skyGround.Climate.OceanCoverageFraction:P1}");

        // 100% water -> full Waterworld submerged several meters above the highest peak!
        Assert.True(oceanWorld.Climate.HasWater);
        Assert.Equal(1.0f, oceanWorld.Climate.OceanCoverageFraction, precision: 3);
        Assert.True(oceanWorld.SeaLevelMeters > earthGround.SeaLevelMeters + 25f);
        var rng = new Random(7);
        for (int i = 0; i < 64; i++)
        {
            var dir = Vector3D.Normalize(new Vector3D<double>(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1));
            Assert.True(oceanWorld.WaterDepthAt(dir) > 1.0f, $"Expected full waterworld to submerge every point, got depth {oceanWorld.WaterDepthAt(dir):F2} m");
        }
    }

    [Fact]
    public void PlanetClimate_BuildAndQueriesAreFast()
    {
        var rules = new GroundRulesPrototype();
        var watch = Stopwatch.StartNew();
        var ground = new PlanetGround(radius: 3000.0, relief: 100f, seaLevel: 0.4f, plates: 12, cells: 500, seed: 24, rules: rules);
        double totalMs = watch.Elapsed.TotalMilliseconds;

        var rng = new Random(123);
        var dirs = new Vector3D<double>[10000];
        for (int i = 0; i < dirs.Length; i++)
        {
            double y = rng.NextDouble() * 2.0 - 1.0;
            double a = rng.NextDouble() * Math.Tau;
            double r = Math.Sqrt(Math.Max(0.0, 1.0 - y * y));
            dirs[i] = new Vector3D<double>(r * Math.Cos(a), y, r * Math.Sin(a));
        }

        watch.Restart();
        float sink = 0f;
        for (int i = 0; i < dirs.Length; i++)
        {
            ground.Climate.Sample(dirs[i], 45f, 0.2f, out float rain, out float warmth, out _);
            sink += rain + warmth + ground.WaterDepthAt(dirs[i], 45f);
        }
        double usPerSample = watch.Elapsed.TotalMicroseconds / dirs.Length;

        Assert.True(float.IsFinite(sink));
        Assert.True(totalMs < 4000.0, $"Full PlanetGround + Climate build too slow: {totalMs:F1} ms");
        Assert.True(usPerSample < 5.0, $"Climate O(1) lookup too slow: {usPerSample:F3} us/sample");
    }
}

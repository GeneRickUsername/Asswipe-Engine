using System.Numerics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Prototypes.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ground;

/// <summary>
/// Deterministic orbital, stellar, and atmospheric inputs that drive <see cref="PlanetClimate"/>.
/// Immutable and value-hashable so <see cref="Systems.Ground.GroundSystem"/> caches climates cleanly across client and server.
/// </summary>
public sealed class ClimateInputs
{
    public const double StefanBoltzmann = 5.670374419e-8;
    public const double SolarEffectiveTempK = 5778.0;

    /// <summary>Optional reference to the active solar system for exact multi-body Keplerian insolation integration.</summary>
    public SolarSystem? System { get; init; }
    public int BodyIndex { get; init; } = -1;

    /// <summary>Fallback single-star top-of-atmosphere flux at semi-major axis (W/m²) when no <see cref="System"/> is attached.</summary>
    public double FallbackFluxWm2 { get; init; } = 1361.0;

    /// <summary>Axial obliquity (degrees).</summary>
    public double TiltDegrees { get; init; } = 23.44;
    /// <summary>Sidereal rotation period (hours; negative = retrograde, 0 = tidally locked to parent).</summary>
    public double TurnHours { get; init; } = 23.9345;
    /// <summary>True when tidally locked directly to a star (eyeball climate with substellar day / antistellar night).</summary>
    public bool TidallyLockedToStar { get; init; }

    /// <summary>Sea-level atmospheric pressure (kPa). 0 = airless vacuum.</summary>
    public float SurfacePressureKpa { get; init; } = 101.325f;
    /// <summary>Additional greenhouse optical depth contributed by trace greenhouse gases (CO₂, CH₄, etc.).</summary>
    public float ExtraGreenhouseTau { get; init; }
    /// <summary>Optional explicit greenhouse optical depth override (&gt; 0).</summary>
    public float GreenhouseOverride { get; init; }
    /// <summary>Optional Bond albedo override in (0, 0.95]; 0 infers physically from ocean/land/ice.</summary>
    public float AlbedoOverride { get; init; }
    /// <summary>Global ocean level ratio in [0, 1]. 0 = completely dry world.</summary>
    public float WaterLevelRatio { get; init; } = 0.4f;
    /// <summary>Whether the planet has an active liquid ocean/hydrological cycle (false for airless/dry bodies).</summary>
    public bool HasAtmosphere { get; init; } = true;

    /// <summary>Deterministic signature used as part of planet ground cache keys.</summary>
    public ulong Fingerprint { get; init; }

    /// <summary>Default Earth-like orbital and atmospheric inputs used when a planet is built without a SolarSystem.</summary>
    public static ClimateInputs EarthLike(float waterLevelRatio)
    {
        bool hasAir = waterLevelRatio > 0f;
        var inputs = new ClimateInputs
        {
            FallbackFluxWm2 = 1361.0,
            TiltDegrees = 23.44,
            TurnHours = 23.9345,
            TidallyLockedToStar = false,
            SurfacePressureKpa = hasAir ? 101.325f : 0f,
            WaterLevelRatio = waterLevelRatio,
            HasAtmosphere = hasAir,
            Fingerprint = ComputeFingerprint(-1, 1361.0, 23.44, 23.9345, false, hasAir ? 101.325f : 0f, 0f, 0f, 0f, waterLevelRatio, hasAir, 0UL)
        };
        return inputs;
    }

    /// <summary>
    /// Derives deterministic climate inputs directly from a body's position in a <see cref="SolarSystem"/>
    /// (all stars, Keplerian orbits, axial tilt, spin period/direction, and optional <see cref="AtmosphereComponent"/>).
    /// </summary>
    public static ClimateInputs FromSolarSystem(
        SolarSystem system,
        int bodyIndex,
        AtmosphereComponent? atmosphere,
        float waterLevelRatio)
    {
        var body = system.Bodies[bodyIndex];
        int parent = system.Around(bodyIndex);
        bool lockedToStar = body.Turn == 0.0 && parent >= 0 && system.Bodies[parent].Star;

        bool hasAir = atmosphere.HasValue && atmosphere.Value.SurfacePressure > 0.05f;
        float pressure = hasAir ? atmosphere!.Value.SurfacePressure : 0f;
        float extraGh = ComputeExtraGreenhouseTau(atmosphere);

        ulong sysHash = 14695981039346656037UL;
        void Mix(ulong v) { sysHash ^= v; sysHash *= 1099511628211UL; }
        for (int i = 0; i < system.Bodies.Count; i++)
        {
            var b = system.Bodies[i];
            if (!b.Star && i != bodyIndex && !IsAncestor(system, bodyIndex, i)) continue;
            Mix((ulong)i);
            Mix((ulong)BitConverter.DoubleToInt64Bits(b.Radius));
            Mix((ulong)BitConverter.DoubleToInt64Bits(b.Temperature));
            Mix((ulong)BitConverter.DoubleToInt64Bits(b.Luminosity));
            Mix((ulong)BitConverter.SingleToInt32Bits(b.Color.X));
            Mix((ulong)BitConverter.SingleToInt32Bits(b.Color.Y));
            Mix((ulong)BitConverter.SingleToInt32Bits(b.Color.Z));
            if (system.Around(i) >= 0)
            {
                var orb = system.OrbitOf(i);
                Mix((ulong)BitConverter.DoubleToInt64Bits(orb.Position.X));
                Mix((ulong)BitConverter.DoubleToInt64Bits(orb.Position.Y));
                Mix((ulong)BitConverter.DoubleToInt64Bits(orb.Position.Z));
                Mix((ulong)BitConverter.DoubleToInt64Bits(orb.Velocity.X));
                Mix((ulong)BitConverter.DoubleToInt64Bits(orb.Velocity.Y));
                Mix((ulong)BitConverter.DoubleToInt64Bits(orb.Velocity.Z));
            }
        }

        ulong fp = ComputeFingerprint(
            bodyIndex, 0.0, body.Tilt, body.Turn, lockedToStar,
            pressure, extraGh, body.Greenhouse, body.Albedo, waterLevelRatio, hasAir, sysHash);

        return new ClimateInputs
        {
            System = system,
            BodyIndex = bodyIndex,
            TiltDegrees = body.Tilt,
            TurnHours = body.Turn,
            TidallyLockedToStar = lockedToStar,
            SurfacePressureKpa = pressure,
            ExtraGreenhouseTau = extraGh,
            GreenhouseOverride = body.Greenhouse,
            AlbedoOverride = body.Albedo,
            WaterLevelRatio = waterLevelRatio,
            HasAtmosphere = hasAir,
            Fingerprint = fp
        };
    }

    private static bool IsAncestor(SolarSystem system, int body, int candidate)
    {
        for (int p = system.Around(body); p >= 0; p = system.Around(p))
            if (p == candidate) return true;
        return false;
    }

    /// <summary>Infers effective stellar photosphere temperature (K) from RGB color chromaticity when not explicitly authored.</summary>
    public static double InferStarTemperatureK(in SkyBody star)
    {
        if (star.Temperature > 200.0) return star.Temperature;
        Vector3 c = star.Color;
        float maxC = MathF.Max(c.X, MathF.Max(c.Y, MathF.Max(c.Z, 1e-4f)));
        float r = c.X / maxC, g = c.Y / maxC, b = c.Z / maxC;
        // Solar reference [1.0, 0.96, 0.90] -> 5778 K; K-dwarf [1.0, 0.62, 0.38] -> ~4150 K; M-dwarf [1.0, 0.35, 0.15] -> ~3100 K; Blue B/A [0.65, 0.82, 1.0] -> ~9800 K.
        if (b >= r * 0.98f)
        {
            float blueExcess = Math.Clamp((b - r) / MathF.Max(b, 0.1f), 0f, 0.65f);
            return 6400.0 + blueExcess * 14000.0;
        }
        // Warm stars: interpolate smoothly on B/R ratio anchored at solar B/R = 0.90 -> 5778 K
        float br = Math.Clamp(b / MathF.Max(r, 0.05f), 0.05f, 1.0f);
        return 2500.0 + Math.Pow(br / 0.90, 0.82) * (SolarEffectiveTempK - 2500.0);
    }

    private static float ComputeExtraGreenhouseTau(AtmosphereComponent? air)
    {
        if (!air.HasValue || air.Value.Gases == null || air.Value.Gases.Count == 0) return 0f;
        float total = 0f;
        foreach (var v in air.Value.Gases.Values) total += MathF.Max(0f, v);
        if (total <= 1e-5f) return 0f;
        float tau = 0f;
        float pBar = MathF.Max(0f, air.Value.SurfacePressure / 101.325f);
        foreach (var (gas, part) in air.Value.Gases)
        {
            if (part <= 0f) continue;
            float frac = part / total;
            if (gas.Contains("CarbonDioxide", StringComparison.OrdinalIgnoreCase) || gas.Equals("CO2", StringComparison.OrdinalIgnoreCase))
                tau += 2.2f * MathF.Pow(frac * pBar, 0.55f);
            else if (gas.Contains("Methane", StringComparison.OrdinalIgnoreCase) || gas.Equals("CH4", StringComparison.OrdinalIgnoreCase))
                tau += 3.5f * MathF.Pow(frac * pBar, 0.50f);
            else if (gas.Contains("Water", StringComparison.OrdinalIgnoreCase) || gas.Contains("Steam", StringComparison.OrdinalIgnoreCase))
                tau += 1.6f * MathF.Pow(frac * pBar, 0.50f);
        }
        return tau;
    }

    private static ulong ComputeFingerprint(
        int bodyIndex, double flux, double tilt, double turn, bool locked,
        float pressure, float extraGh, float ghOverride, float albedo, float sea, bool hasAir, ulong sysHash)
    {
        ulong h = 14695981039346656037UL ^ sysHash;
        void Mix(ulong v) { h ^= v; h *= 1099511628211UL; }
        Mix((ulong)bodyIndex);
        Mix((ulong)BitConverter.DoubleToInt64Bits(flux));
        Mix((ulong)BitConverter.DoubleToInt64Bits(tilt));
        Mix((ulong)BitConverter.DoubleToInt64Bits(turn));
        Mix(locked ? 1UL : 0UL);
        Mix((ulong)BitConverter.SingleToInt32Bits(pressure));
        Mix((ulong)BitConverter.SingleToInt32Bits(extraGh));
        Mix((ulong)BitConverter.SingleToInt32Bits(ghOverride));
        Mix((ulong)BitConverter.SingleToInt32Bits(albedo));
        Mix((ulong)BitConverter.SingleToInt32Bits(sea));
        Mix(hasAir ? 1UL : 0UL);
        return h;
    }
}

/// <summary>
/// Deterministic, physically-driven global planetary climate and basin hydrology map on a 128×64 spherical grid:
/// <list type="number">
/// <item>Exact multi-star Keplerian annual insolation (scale-invariant Stefan-Boltzmann <c>σ T⁴ (R/d)²</c>, obliquity, eccentricity, binary suns, tidal locking).</item>
/// <item>2D spherical Energy Balance Model (greenhouse optical depth, ice-albedo feedback, atmospheric &amp; maritime heat diffusion).</item>
/// <item>Rotation-driven Hadley/Ferrel/Polar wind belts (retrograde-aware) with Clausius-Clapeyron moisture advection &amp; orographic rain shadows.</item>
/// <item>Climate-coupled Priority-Flood basin hydrology: arid landlocked sub-sea-level desert depressions stay dry while humid closed highland basins form elevated lakes/seas above global sea level.</item>
/// </list>
/// Built once off-thread in ~5–10 ms; all runtime lookups are O(1) bilinear table reads.
/// </summary>
public sealed class PlanetClimate
{
    public const int Width = 128;
    public const int Height = 64;

    private const float DrySentinel = float.NaN;

    private readonly float[] _tempF = new float[Width * Height];        // sea-level-equivalent annual mean temperature (°F)
    private readonly float[] _rain = new float[Width * Height];         // annual mean precipitation [0..1]
    private readonly float[] _insolation = new float[Width * Height];   // annual mean top-of-atmosphere flux (W/m²)
    private readonly float[] _waterLevel = new float[Width * Height];   // local water surface (m over radius), or NaN when dry
    private readonly Vector2[] _wind = new Vector2[Width * Height];     // prevailing surface wind (east, north) normalized

    private readonly float _relief;
    private readonly float _seaMeters;
    private readonly float _lapsePerReliefF;
    private readonly uint _seed;
    private readonly bool _hasWater;

    public ClimateInputs Inputs { get; }
    public bool HasWater => _hasWater;
    /// <summary>Resolved physical global water surface (m over radius) derived from water percentage and topography, or <see cref="float.NegativeInfinity"/> when dry.</summary>
    public float ResolvedSeaMeters => _hasWater ? _seaMeters : float.NegativeInfinity;
    /// <summary>Area-weighted fraction of the planet surface covered by liquid water (oceans + inland seas + highland lakes) in [0, 1].</summary>
    public float OceanCoverageFraction { get; private set; }
    public double MeanInsolationWm2 { get; }
    public float EquilibriumTempK { get; }
    public float GreenhouseDeltaK { get; }
    public float MeanTemperatureC { get; }
    public float MinTemperatureC { get; }
    public float MaxTemperatureC { get; }
    public float MeanRain { get; }
    public int CirculationCells { get; }
    public bool TidallyLockedToStar => Inputs.TidallyLockedToStar;
    public int DrySubSeaBasinCount { get; private set; }
    public int ElevatedLakeBasinCount { get; private set; }
    public bool HasVariableWaterLevels { get; private set; }

    public PlanetClimate(
        ClimateInputs inputs,
        Func<Vector3D<double>, (float Height, float Rugged)> sampleCrust,
        float relief,
        float waterAmount,
        uint seed)
    {
        Inputs = inputs;
        _relief = MathF.Max(relief, 1f);
        _seed = seed;
        float clampedWater = Math.Clamp(waterAmount, 0f, 1f);
        _hasWater = clampedWater > 0.0005f && inputs.HasAtmosphere;

        // Elevation lapse cooling scaled to planet relief (airless bodies have minimal adiabatic lapse rate)
        float airFactor = inputs.HasAtmosphere ? Math.Clamp(inputs.SurfacePressureKpa / (inputs.SurfacePressureKpa + 18f), 0.12f, 1f) : 0.06f;
        _lapsePerReliefF = 95f * airFactor;

        // 1. Sample base topography on the 128×64 climate grid
        var elev = new float[Width * Height];
        var rugged = new float[Width * Height];
        var cosLat = new float[Height];
        var sinLat = new float[Height];
        for (int r = 0; r < Height; r++)
        {
            float lat = ((r + 0.5f) / Height - 0.5f) * MathF.PI;
            (sinLat[r], cosLat[r]) = MathF.SinCos(lat);
        }
        Parallel.For(0, Height, r =>
        {
            float cl = cosLat[r], sl = sinLat[r];
            for (int c = 0; c < Width; c++)
            {
                float lon = ((c + 0.5f) / Width - 0.5f) * MathF.Tau;
                var (sLon, cLon) = MathF.SinCos(lon);
                var dir = new Vector3D<double>(cl * cLon, sl, cl * sLon);
                var (h, rg) = sampleCrust(dir);
                int idx = r * Width + c;
                elev[idx] = h;
                rugged[idx] = rg;
            }
        });

        // 1b. Resolve physical sea level from volumetric water percentage [0..1]:
        //     0.0 = bone-dry (no water), 0.4 = Earth-like seas, 1.0 = Waterworld submerged several meters above the highest peak!
        _seaMeters = _hasWater ? SolveSeaLevelFromWaterVolume(elev, cosLat, clampedWater, _relief) : float.NegativeInfinity;

        // 2. Integrate exact annual-mean orbital insolation from space/stars
        double meanInsol = ComputeAnnualInsolation(inputs, cosLat, sinLat, out Vector3D<double> substellarDir);
        MeanInsolationWm2 = meanInsol;

        // 3. Solve 2D spherical Energy Balance Model (greenhouse + ice-albedo + atmospheric/oceanic heat diffusion)
        var (eqK, ghDeltaK) = SolveTemperatureEbm(inputs, elev, cosLat, meanInsol);
        EquilibriumTempK = eqK;
        GreenhouseDeltaK = ghDeltaK;

        // 4. Compute rotation-driven prevailing wind belts & Clausius-Clapeyron moisture advection + orographic rain shadows
        CirculationCells = ComputeCirculationCells(inputs);
        SolveWindAndPrecipitation(inputs, elev, rugged, cosLat, sinLat, substellarDir);

        // 5. Solve climate-coupled basin hydrology (global ocean BFS, dry sub-sea-level desert basins, elevated highland lakes)
        SolveBasinHydrology(elev, cosLat, clampedWater);

        // 6. Summary telemetry (area-weighted by cos(latitude))
        double wSum = 0.0, tSum = 0.0, rSum = 0.0;
        float tMin = float.MaxValue, tMax = float.MinValue;
        for (int r = 0; r < Height; r++)
        {
            double w = cosLat[r];
            for (int c = 0; c < Width; c++)
            {
                int i = r * Width + c;
                float tc = (_tempF[i] - 32f) / 1.8f;
                tSum += tc * w;
                rSum += _rain[i] * w;
                wSum += w;
                if (tc < tMin) tMin = tc;
                if (tc > tMax) tMax = tc;
            }
        }
        MeanTemperatureC = wSum > 0 ? (float)(tSum / wSum) : 15f;
        MinTemperatureC = tMin;
        MaxTemperatureC = tMax;
        MeanRain = wSum > 0 ? (float)(rSum / wSum) : 0f;
    }

    /// <summary>O(1) bilinear lookup of normalized (Rain, Warmth) and temperature (°F) at any unit direction and elevation.</summary>
    public void Sample(in Vector3D<double> direction, float heightMeters, float rugged, out float rain, out float warmth, out float tempF)
    {
        BilinearCoords(direction, out int c0, out int c1, out int r0, out int r1, out float fu, out float fv);
        int i00 = r0 * Width + c0, i10 = r0 * Width + c1;
        int i01 = r1 * Width + c0, i11 = r1 * Width + c1;

        float baseTempF = Bilerp(_tempF[i00], _tempF[i10], _tempF[i01], _tempF[i11], fu, fv);
        float baseRain = Bilerp(_rain[i00], _rain[i10], _rain[i01], _rain[i11], fu, fv);

        // Subtle high-frequency micro-climate warp (±2.5°F / ±0.035 rain) so biome transitions never show 128×64 grid lines
        float micro = GroundNoise.At(direction * 11.0, _seed ^ 0xC1u);
        float seaRef = _hasWater ? _seaMeters : 0f;
        float aboveSea = MathF.Max(0f, (heightMeters - seaRef) / _relief);
        tempF = baseTempF - aboveSea * _lapsePerReliefF + micro * 3.0f;
        warmth = Math.Clamp((tempF + 150f) / 300f, 0f, 1f);

        if (_hasWater)
        {
            // Fine-scale local orographic lift on sharp ridges
            float microRain = baseRain + rugged * 0.06f * baseRain + micro * 0.035f;
            rain = Math.Clamp(microRain, 0f, 1f);
        }
        else
        {
            rain = 0f;
        }
    }

    /// <summary>Annual mean surface temperature in °F at <paramref name="direction"/> and <paramref name="heightMeters"/>.</summary>
    public float TemperatureFahrenheitAt(in Vector3D<double> direction, float heightMeters)
    {
        Sample(direction, heightMeters, 0f, out _, out _, out float tf);
        return tf;
    }

    /// <summary>Annual mean surface temperature in °C at <paramref name="direction"/> and <paramref name="heightMeters"/>.</summary>
    public float TemperatureCelsiusAt(in Vector3D<double> direction, float heightMeters) =>
        (TemperatureFahrenheitAt(direction, heightMeters) - 32f) / 1.8f;

    /// <summary>Annual mean top-of-atmosphere stellar insolation (W/m²) at <paramref name="direction"/>.</summary>
    public float InsolationAt(in Vector3D<double> direction)
    {
        BilinearCoords(direction, out int c0, out int c1, out int r0, out int r1, out float fu, out float fv);
        return Bilerp(_insolation[r0 * Width + c0], _insolation[r0 * Width + c1], _insolation[r1 * Width + c0], _insolation[r1 * Width + c1], fu, fv);
    }

    /// <summary>
    /// Local water surface elevation (m over radius) at <paramref name="direction"/>, or <see cref="float.NaN"/> if
    /// that region is an arid dry basin with no water table (including sub-sea-level deserts).
    /// </summary>
    public float WaterLevelAt(in Vector3D<double> direction)
    {
        if (!_hasWater) return DrySentinel;
        if (!HasVariableWaterLevels) return _seaMeters;

        double u = (Math.Atan2(direction.Z, direction.X) / Math.Tau + 0.5) * Width;
        double v = (Math.Asin(Math.Clamp(direction.Y, -1.0, 1.0)) / Math.PI + 0.5) * Height;
        int col = ((int)Math.Floor(u) % Width + Width) % Width;
        int row = Math.Clamp((int)Math.Floor(v), 0, Height - 1);
        return _waterLevel[row * Width + col];
    }

    /// <summary>
    /// Local water depth (m) at <paramref name="direction"/> given terrain <paramref name="heightMeters"/>.
    /// Positive = submerged in global ocean, endorheic sea, or elevated highland lake; negative = dry land
    /// (returns &lt;= -20 m inside dry sub-sea-level desert depressions).
    /// </summary>
    public float WaterDepthAt(in Vector3D<double> direction, float heightMeters)
    {
        if (!_hasWater) return -20f;
        float wl = WaterLevelAt(direction);
        if (float.IsNaN(wl)) return -20f;
        return wl - heightMeters;
    }

    /// <summary>
    /// Effective elevation (m over radius) passed into <c>terrain.frag</c> so dry sub-sea-level deserts render as dry land
    /// (never seabed rock or fallback blue water) and elevated highland lakes get natural beaches &amp; wet shorelines at their local water level.
    /// </summary>
    public float EffectiveHeightForTerrainShader(in Vector3D<double> direction, float heightMeters)
    {
        if (!_hasWater || !HasVariableWaterLevels) return heightMeters;
        float wl = WaterLevelAt(direction);
        if (float.IsNaN(wl))
            return MathF.Max(heightMeters, _seaMeters + 0.08f * _relief);
        if (MathF.Abs(wl - _seaMeters) < 0.05f)
            return heightMeters;
        return _seaMeters + (heightMeters - wl);
    }

    /// <summary>
    /// Prevailing surface wind direction in planet-local coordinates (unit-ish tangent vector) at <paramref name="direction"/>.
    /// </summary>
    public Vector3 PrevailingWindAt(in Vector3D<double> direction)
    {
        BilinearCoords(direction, out int c0, out int c1, out int r0, out int r1, out float fu, out float fv);
        Vector2 w = Vector2.Lerp(
            Vector2.Lerp(_wind[r0 * Width + c0], _wind[r0 * Width + c1], fu),
            Vector2.Lerp(_wind[r1 * Width + c0], _wind[r1 * Width + c1], fu), fv);
        Vector3 up = new((float)direction.X, (float)direction.Y, (float)direction.Z);
        Vector3 east = Vector3.Cross(Vector3.UnitY, up);
        east = east.LengthSquared() > 1e-6f ? Vector3.Normalize(east) : Vector3.UnitX;
        // East increases longitude (atan2(z, x)): (-sinLon, 0, cosLon) = Cross(UnitY, up) negated -> Cross(up, UnitY)? Wait:
        // d/dlon (cosLat*cosLon, sinLat, cosLat*sinLon) = (-sinLon, 0, cosLon) = Cross(UnitY, (cosLon, 0, sinLon)) -> (0,1,0) x (cx,0,cz) = (cz, 0, -cx)!
        // Negate so +east points along increasing longitude!
        east = -east;
        Vector3 north = Vector3.Normalize(Vector3.Cross(east, up));
        return east * w.X + north * w.Y;
    }

    // =========================================================================================================
    // 0. Volumetric Water Percentage -> Physical Sea Level (0 = Bone-Dry, 1 = Full Waterworld Above Highest Peak)
    // =========================================================================================================

    private static float SolveSeaLevelFromWaterVolume(float[] elev, float[] cosLat, float waterAmount, float relief)
    {
        float minH = float.MaxValue, maxH = float.MinValue;
        for (int i = 0; i < elev.Length; i++)
        {
            if (elev[i] < minH) minH = elev[i];
            if (elev[i] > maxH) maxH = elev[i];
        }
        // At 100% water, submerge the entire planet several meters above its highest mountain peak!
        float submergeHeadroom = Math.Clamp(relief * 0.10f, 6f, 25f);
        float topWaterH = maxH + submergeHeadroom;
        if (waterAmount >= 0.9995f) return topWaterH;
        if (maxH - minH < 1e-3f) return minH + waterAmount * submergeHeadroom;

        // Solve exact physical water volume V(L) = integral(max(0, L - elev) dA) against maxVol = V(topWaterH)!
        // Using waterAmount^2.4 matches natural hypsometric volume scaling (volume grows quadratically with depth as
        // flooded basins expand): 0.0 = bone-dry, 0.4 = Earth-like seas (~35-45% coverage), 1.0 = full Waterworld
        // submerged several meters above the planet's highest mountain peak!
        double VolumeAt(float level)
        {
            double vol = 0.0;
            for (int r = 0; r < Height; r++)
            {
                double w = cosLat[r];
                int rowOff = r * Width;
                for (int c = 0; c < Width; c++)
                {
                    float d = level - elev[rowOff + c];
                    if (d > 0f) vol += d * w;
                }
            }
            return vol;
        }

        double maxVol = VolumeAt(topWaterH);
        if (maxVol <= 1e-6) return topWaterH;
        double targetVol = maxVol * Math.Pow(waterAmount, 2.8);

        float lo = minH, hi = topWaterH;
        for (int iter = 0; iter < 28; iter++)
        {
            float mid = 0.5f * (lo + hi);
            if (VolumeAt(mid) < targetVol) lo = mid;
            else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    // =========================================================================================================
    // 1. Exact Multi-Star Orbital-Spin Annual Insolation Integrator
    // =========================================================================================================

    private double ComputeAnnualInsolation(ClimateInputs inputs, float[] cosLat, float[] sinLat, out Vector3D<double> substellarDir)
    {
        substellarDir = Vector3D<double>.UnitX;
        Array.Clear(_insolation);

        if (inputs.System != null && inputs.BodyIndex >= 0 && inputs.BodyIndex < inputs.System.Bodies.Count)
        {
            var sys = inputs.System;
            int bodyIdx = inputs.BodyIndex;
            var stars = new List<(int Index, double ScaleFlux)>();
            for (int i = 0; i < sys.Bodies.Count; i++)
            {
                var sb = sys.Bodies[i];
                if (!sb.Star || i == bodyIdx) continue;
                double tStar = ClimateInputs.InferStarTemperatureK(sb);
                double lumMult = sb.Luminosity > 0.0 ? sb.Luminosity : 1.0;
                double rMeters = sb.Radius * 1000.0;
                // F(d) = lumMult * sigma * T^4 * (R / d)^2  -> store numerator = lumMult * sigma * T^4 * R^2
                double fluxNum = lumMult * ClimateInputs.StefanBoltzmann * Math.Pow(tStar, 4.0) * rMeters * rMeters;
                stars.Add((i, fluxNum));
            }

            if (stars.Count > 0)
            {
                // Find heliocentric orbital period (walk up parent chain for moons!)
                int orbitBody = bodyIdx;
                while (sys.Around(orbitBody) >= 0 && !sys.Bodies[sys.Around(orbitBody)].Star)
                    orbitBody = sys.Around(orbitBody);
                double period = sys.Around(orbitBody) >= 0 ? sys.OrbitOf(orbitBody).Period : 86400.0 * 365.25;
                if (!double.IsFinite(period) || period <= 0.0) period = 86400.0 * 365.25;

                // If multiple stars orbit each other, pick a span covering at least 1 planet year and 1 companion orbit
                double span = period;
                foreach (var (si, _) in stars)
                {
                    if (sys.Around(si) >= 0)
                    {
                        double sp = sys.OrbitOf(si).Period;
                        if (double.IsFinite(sp) && sp > 0.0)
                            span = Math.Max(span, Math.Min(Math.Max(period, sp) * 2.0, period * 4.0));
                    }
                }

                const int Samples = 48;
                var body = sys.Bodies[bodyIdx];
                const double Deg = Math.PI / 180.0;
                var lean = Quaternion<double>.CreateFromAxisAngle(
                    new Vector3D<double>(Math.Cos(body.TiltToward * Deg), 0.0, -Math.Sin(body.TiltToward * Deg)),
                    -body.Tilt * Deg);
                var northPoleWorld = Vector3D.Transform(Vector3D<double>.UnitY, lean);

                if (inputs.TidallyLockedToStar)
                {
                    // Full 2D (lat, lon) body-fixed integration -> authentic eyeball climate + orbital libration!
                    Vector3D<double> sumSub = default;
                    for (int k = 0; k < Samples; k++)
                    {
                        double t = (k + 0.5) / Samples * span;
                        var invTurn = Quaternion<double>.Conjugate(sys.Turned(bodyIdx, t));
                        foreach (var (si, fluxNum) in stars)
                        {
                            var toStar = sys.Between(bodyIdx, si, t);
                            double dist2 = toStar.LengthSquared;
                            if (dist2 < 1.0) continue;
                            double flux = fluxNum / dist2;
                            var dirLocal = Vector3D.Normalize(Vector3D.Transform(toStar, invTurn));
                            sumSub += dirLocal * flux;

                            for (int r = 0; r < Height; r++)
                            {
                                float cl = cosLat[r], sl = sinLat[r];
                                for (int c = 0; c < Width; c++)
                                {
                                    float lon = ((c + 0.5f) / Width - 0.5f) * MathF.Tau;
                                    var (sLon, cLon) = MathF.SinCos(lon);
                                    double cosZ = cl * cLon * dirLocal.X + sl * dirLocal.Y + cl * sLon * dirLocal.Z;
                                    if (cosZ > 0.0) _insolation[r * Width + c] += (float)(flux * cosZ / Samples);
                                }
                            }
                        }
                    }
                    if (sumSub.LengthSquared > 1e-12) substellarDir = Vector3D.Normalize(sumSub);
                }
                else
                {
                    // Exact Milankovitch analytical diurnal average per orbital sample (handles any obliquity, eccentricity, & multi-star!)
                    var latInsol = new double[Height];
                    for (int k = 0; k < Samples; k++)
                    {
                        double t = (k + 0.5) / Samples * span;
                        foreach (var (si, fluxNum) in stars)
                        {
                            var toStar = sys.Between(bodyIdx, si, t);
                            double dist2 = toStar.LengthSquared;
                            if (dist2 < 1.0) continue;
                            double flux = fluxNum / dist2;
                            var dirWorld = toStar / Math.Sqrt(dist2);
                            double sinDec = Math.Clamp(Vector3D.Dot(dirWorld, northPoleWorld), -1.0, 1.0);
                            double cosDec = Math.Sqrt(Math.Max(0.0, 1.0 - sinDec * sinDec));
                            double tanDec = cosDec > 1e-8 ? sinDec / cosDec : Math.Sign(sinDec) * 1e8;

                            for (int r = 0; r < Height; r++)
                            {
                                double sl = sinLat[r], cl = cosLat[r];
                                double tanLat = cl > 1e-8 ? sl / cl : Math.Sign(sl) * 1e8;
                                double cosH0 = Math.Clamp(-tanLat * tanDec, -1.0, 1.0);
                                double h0 = Math.Acos(cosH0);
                                double dailyMeanCosZ = (h0 * sl * sinDec + cl * cosDec * Math.Sin(h0)) / Math.PI;
                                latInsol[r] += flux * Math.Max(0.0, dailyMeanCosZ) / Samples;
                            }
                        }
                    }
                    for (int r = 0; r < Height; r++)
                    {
                        float val = (float)latInsol[r];
                        for (int c = 0; c < Width; c++) _insolation[r * Width + c] = val;
                    }
                }

                return AreaWeightedMean(_insolation, cosLat);
            }
        }

        // Standalone fallback (no SolarSystem attached): exact Milankovitch integration using FallbackFluxWm2 and TiltDegrees
        double tiltRad = inputs.TiltDegrees * (Math.PI / 180.0);
        const int FallbackSteps = 32;
        var latMean = new double[Height];
        for (int k = 0; k < FallbackSteps; k++)
        {
            double orbAngle = (k + 0.5) / FallbackSteps * Math.Tau;
            double sinDec = Math.Sin(tiltRad) * Math.Sin(orbAngle);
            double cosDec = Math.Sqrt(Math.Max(0.0, 1.0 - sinDec * sinDec));
            double tanDec = cosDec > 1e-8 ? sinDec / cosDec : Math.Sign(sinDec) * 1e8;
            for (int r = 0; r < Height; r++)
            {
                double sl = sinLat[r], cl = cosLat[r];
                double tanLat = cl > 1e-8 ? sl / cl : Math.Sign(sl) * 1e8;
                double h0 = Math.Acos(Math.Clamp(-tanLat * tanDec, -1.0, 1.0));
                double dailyMeanCosZ = (h0 * sl * sinDec + cl * cosDec * Math.Sin(h0)) / Math.PI;
                latMean[r] += inputs.FallbackFluxWm2 * Math.Max(0.0, dailyMeanCosZ) / FallbackSteps;
            }
        }
        for (int r = 0; r < Height; r++)
        {
            float val = (float)latMean[r];
            for (int c = 0; c < Width; c++) _insolation[r * Width + c] = val;
        }
        return AreaWeightedMean(_insolation, cosLat);
    }

    // =========================================================================================================
    // 2. 2D Spherical Energy Balance Model (Greenhouse + Ice-Albedo + Heat Diffusion)
    // =========================================================================================================

    private (float EqK, float GhDeltaK) SolveTemperatureEbm(ClimateInputs inputs, float[] elev, float[] cosLat, double meanInsol)
    {
        // Compute greenhouse optical depth from atmosphere & oceans:
        //  - Airless: tau = 0
        //  - Earth (101.3 kPa + ocean): tau ~ 0.80 -> (1 + 0.75*tau)^0.25 = 1.125 -> +32 K greenhouse (255 K -> 287 K = 14 C)
        //  - Thick CO2 / Venusian: high ExtraGreenhouseTau -> strong runaway warming
        float tauGh;
        if (inputs.GreenhouseOverride > 0f)
        {
            tauGh = inputs.GreenhouseOverride;
        }
        else if (!inputs.HasAtmosphere)
        {
            tauGh = 0f;
        }
        else
        {
            float pBar = MathF.Max(0f, inputs.SurfacePressureKpa / 101.325f);
            float baseAir = 0.48f * MathF.Pow(pBar, 0.55f);
            float waterVapor = _hasWater ? 0.32f * MathF.Pow(pBar, 0.40f) : 0f;
            tauGh = baseAir + waterVapor + inputs.ExtraGreenhouseTau;
        }

        double ghGain = Math.Pow(1.0 + 0.75 * tauGh, 0.25);
        double defaultAlbedo = inputs.AlbedoOverride > 0f
            ? Math.Clamp(inputs.AlbedoOverride, 0.02f, 0.95f)
            : (inputs.HasAtmosphere ? (_hasWater ? 0.29 : 0.25) : 0.12);

        double globalEqK = meanInsol > 1e-4
            ? Math.Pow(Math.Max(0.0, (1.0 - defaultAlbedo) * meanInsol / ClimateInputs.StefanBoltzmann), 0.25)
            : 3.0;
        double globalGhDeltaK = globalEqK * (ghGain - 1.0);

        // Two-pass radiative-diffusive EBM with smooth ice-albedo feedback
        var tempK = new float[Width * Height];
        var nextK = new float[Width * Height];
        var radTarget = new float[Width * Height];

        // Lateral heat diffusion coefficient scales with atmospheric mass (and stronger for slow/tidally-locked rotators)
        float pNorm = inputs.HasAtmosphere ? inputs.SurfacePressureKpa / (inputs.SurfacePressureKpa + 35f) : 0f;
        float rotFactor = inputs.TidallyLockedToStar
            ? 1.45f
            : (Math.Abs(inputs.TurnHours) > 1e-3 ? Math.Clamp((float)Math.Pow(Math.Abs(inputs.TurnHours) / 24.0, 0.25), 0.72f, 1.50f) : 1.35f);
        float diffRate = pNorm * 0.24f * rotFactor;
        int diffIters = inputs.HasAtmosphere ? 26 : 0;

        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < Width * Height; i++)
            {
                bool ocean = _hasWater && elev[i] <= _seaMeters;
                float alb;
                if (inputs.AlbedoOverride > 0f)
                {
                    alb = Math.Clamp(inputs.AlbedoOverride, 0.02f, 0.95f);
                }
                else if (!inputs.HasAtmosphere)
                {
                    alb = 0.12f;
                }
                else
                {
                    float baseAlb = ocean ? 0.23f : 0.31f;
                    if (pass == 1)
                    {
                        // Smooth ice-albedo feedback below 268 K (-5 C)
                        float iceT = Math.Clamp((270f - tempK[i]) / 26f, 0f, 1f);
                        float iceAlb = ocean ? 0.56f : 0.62f;
                        alb = baseAlb + (iceAlb - baseAlb) * iceT;
                    }
                    else
                    {
                        alb = baseAlb;
                    }
                }

                double absFlux = Math.Max(0.0, (1.0 - alb) * _insolation[i]);
                double tEq = absFlux > 1e-5 ? Math.Pow(absFlux / ClimateInputs.StefanBoltzmann, 0.25) : 35.0;
                // Radiative target temperature including greenhouse warming (clamp cold night side smoothly)
                double tRad = Math.Max(35.0, tEq * ghGain);
                radTarget[i] = (float)tRad;
                if (pass == 0) tempK[i] = (float)tRad;
            }

            // Spherical relaxation: diffuses heat across latitudes & longitudes while relaxing toward local radiative target
            // Balance parameter `relax` controls equator-to-pole contrast (~45-55 C on Earth-like worlds)
            float relax = inputs.HasAtmosphere ? Math.Clamp(0.085f / MathF.Max(rotFactor, 0.5f), 0.04f, 0.14f) : 1f;
            for (int iter = 0; iter < diffIters; iter++)
            {
                for (int r = 0; r < Height; r++)
                {
                    float cl = MathF.Max(cosLat[r], 0.08f);
                    int rS = Math.Max(0, r - 1);
                    int rN = Math.Min(Height - 1, r + 1);
                    float wLon = 0.22f / (0.35f + cl); // stronger zonal mixing along latitude bands
                    float wLat = 0.28f;
                    for (int c = 0; c < Width; c++)
                    {
                        int i = r * Width + c;
                        int cW = (c - 1 + Width) & (Width - 1);
                        int cE = (c + 1) & (Width - 1);
                        bool ocean = _hasWater && elev[i] <= _seaMeters;
                        float localDiff = diffRate * (ocean ? 1.25f : 0.92f);

                        float avg = (tempK[r * Width + cW] + tempK[r * Width + cE]) * wLon
                                  + (tempK[rS * Width + c] + tempK[rN * Width + c]) * wLat;
                        float norm = 2f * (wLon + wLat);
                        float diffused = tempK[i] + localDiff * (avg / norm - tempK[i]);
                        nextK[i] = diffused + relax * (radTarget[i] - diffused);
                    }
                }
                (tempK, nextK) = (nextK, tempK);
            }
        }

        // Convert Kelvin -> Fahrenheit for biome/Warmth compatibility ([-150°F, +150°F] maps to Warmth [0, 1])
        for (int i = 0; i < Width * Height; i++)
            _tempF[i] = (tempK[i] - 273.15f) * 1.8f + 32f;

        return ((float)globalEqK, (float)globalGhDeltaK);
    }

    // =========================================================================================================
    // 3. Rotation-Driven Wind Belts + Clausius-Clapeyron Moisture Advection & Orographic Rain Shadows
    // =========================================================================================================

    private static int ComputeCirculationCells(ClimateInputs inputs)
    {
        if (!inputs.HasAtmosphere) return 0;
        if (inputs.TidallyLockedToStar) return 1;
        double absTurn = Math.Abs(inputs.TurnHours);
        if (absTurn <= 0.01 || absTurn > 180.0) return 1; // slow rotator: single global Hadley cell
        if (absTurn < 6.0) return 3;                      // fast terrestrial rotator (e.g. Twin Home 3h): crisp 3-cell bands
        if (absTurn < 72.0) return 3;                     // Earth-like 3-cell (Hadley, Ferrel, Polar)
        return 1;
    }

    private void SolveWindAndPrecipitation(
        ClimateInputs inputs,
        float[] elev,
        float[] rugged,
        float[] cosLat,
        float[] sinLat,
        in Vector3D<double> substellarDir)
    {
        if (!_hasWater)
        {
            Array.Clear(_rain);
            Array.Clear(_wind);
            return;
        }

        // Coriolis sign flips on retrograde planets (Turn < 0)!
        float spinSign = inputs.TurnHours < 0.0 ? -1f : 1f;
        int cells = Math.Max(1, CirculationCells);
        float tiltShift = Math.Clamp((float)Math.Abs(inputs.TiltDegrees) / 90f, 0f, 1f);

        // 3a. Compute prevailing surface wind vector (east, north) & meridional convergence at every grid cell
        var conv = new float[Width * Height];
        for (int r = 0; r < Height; r++)
        {
            float lat = ((r + 0.5f) / Height - 0.5f) * MathF.PI;
            float absLat = MathF.Abs(lat);
            float cl = cosLat[r], sl = sinLat[r];

            for (int c = 0; c < Width; c++)
            {
                int i = r * Width + c;
                if (inputs.TidallyLockedToStar)
                {
                    // Surface winds converge radially toward the hot substellar point!
                    float lon = ((c + 0.5f) / Width - 0.5f) * MathF.Tau;
                    var (sLon, cLon) = MathF.SinCos(lon);
                    Vector3 up = new(cl * cLon, sl, cl * sLon);
                    Vector3 sub = new((float)substellarDir.X, (float)substellarDir.Y, (float)substellarDir.Z);
                    Vector3 toSub = sub - up * Vector3.Dot(sub, up);
                    Vector3 east = new(-sLon, 0f, cLon);
                    Vector3 north = new(-sl * cLon, cl, -sl * sLon);
                    float dLen = toSub.Length();
                    if (dLen > 1e-4f) toSub /= dLen;
                    _wind[i] = new Vector2(Vector3.Dot(toSub, east), Vector3.Dot(toSub, north));
                    float subDot = Math.Clamp(Vector3.Dot(up, sub), -1f, 1f);
                    // Rising wet monsoon near substellar point; subsiding dry air on nightside
                    conv[i] = Math.Clamp(subDot * 1.15f, -0.6f, 1.0f);
                }
                else
                {
                    // Hadley / Ferrel / Polar bands:
                    //  - 3-cell (Earth-like): Trades (<30° westward, equatorward), Westerlies (30..60° eastward, poleward), Polar Easterlies (>60° westward)
                    //  - 1-cell (slow rotator): single equatorward trade cell from pole to equator
                    float uEast, vNorth, cBand;
                    if (cells == 1)
                    {
                        uEast = -0.70f * spinSign * cl;
                        vNorth = -0.65f * MathF.Sign(lat) * MathF.Sin(absLat * 2f);
                        cBand = MathF.Cos(absLat * 2f); // wet rising equator, dry sinking poles
                    }
                    else
                    {
                        // Textbook 3-cell atmospheric circulation (Hadley 0..30°, Ferrel 30..60°, Polar 60..90°):
                        //  - Doldrums (0°), Trade Winds westward (peak 15°), Horse Latitudes (30°),
                        //    Westerlies eastward (peak 45°), Polar Front (60°), Polar Easterlies westward (peak 75°).
                        //  - Retrograde planets (spinSign = -1) reverse all zonal winds and flip rain shadows!
                        float deg = absLat * (180f / MathF.PI);
                        float cellWave = MathF.Sin(absLat * 6f);
                        // Keep gentle trade inflow across the equatorial ITCZ (<12°) so tropical highlands draw ocean moisture
                        float tradeCore = deg < 15f ? (1f - deg / 15f) * 0.35f : 0f;
                        uEast = -(cellWave + tradeCore) * spinSign * MathF.Max(0.28f, cl);
                        vNorth = -cellWave * MathF.Sign(lat) * 0.38f;

                        // Rising belts at equator (0°) & subpolar front (~54°), subsiding subtropical high (~28°) & polar high (90°)
                        float itcz = MathF.Exp(-MathF.Pow(deg / 17f, 2f)) * (1f - 0.35f * tiltShift);
                        float subtropDry = -0.72f * MathF.Exp(-MathF.Pow((deg - 28f) / 11.5f, 2f)) * (1f - 0.45f * tiltShift);
                        float stormTrack = 0.68f * MathF.Exp(-MathF.Pow((deg - 53f) / 14f, 2f));
                        float polarDry = -0.45f * MathF.Exp(-MathF.Pow((90f - deg) / 18f, 2f));
                        cBand = itcz + subtropDry + stormTrack + polarDry;
                    }

                    Vector2 wv = new(uEast, vNorth);
                    float wLen = wv.Length();
                    _wind[i] = wLen > 1e-4f ? wv / wLen : new Vector2(-spinSign, 0f);
                    conv[i] = cBand;
                }
            }
        }

        // 3b. Semi-Lagrangian / upwind Clausius-Clapeyron moisture transport with orographic rainout & leeward rain shadows!
        var moisture = new float[Width * Height];
        var nextMoist = new float[Width * Height];
        var precip = new float[Width * Height];

        // Initialize air column moisture over oceans using Clausius-Clapeyron temperature scaling
        for (int i = 0; i < Width * Height; i++)
        {
            float tc = (_tempF[i] - 32f) / 1.8f;
            float satCap = Math.Clamp(MathF.Exp((tc - 10f) / 22f) * 0.65f, 0.06f, 1.35f);
            bool ocean = elev[i] <= _seaMeters;
            moisture[i] = ocean ? satCap * 0.92f : satCap * 0.25f;
        }

        const int AdvectSteps = 34;
        const float StepCells = 1.25f;
        for (int step = 0; step < AdvectSteps; step++)
        {
            for (int r = 0; r < Height; r++)
            {
                float invCos = 1f / MathF.Max(cosLat[r], 0.18f);
                for (int c = 0; c < Width; c++)
                {
                    int i = r * Width + c;
                    Vector2 w = _wind[i];
                    // Backtrace upwind along prevailing wind
                    float srcC = c - w.X * StepCells * MathF.Min(invCos, 3.0f);
                    float srcR = r - w.Y * StepCells;

                    int sc0 = ((int)MathF.Floor(srcC) % Width + Width) % Width;
                    int sc1 = (sc0 + 1) & (Width - 1);
                    float fc = srcC - MathF.Floor(srcC);
                    int sr0 = Math.Clamp((int)MathF.Floor(srcR), 0, Height - 1);
                    int sr1 = Math.Clamp(sr0 + 1, 0, Height - 1);
                    float fr = Math.Clamp(srcR - MathF.Floor(srcR), 0f, 1f);

                    float incoming = Bilerp(moisture[sr0 * Width + sc0], moisture[sr0 * Width + sc1], moisture[sr1 * Width + sc0], moisture[sr1 * Width + sc1], fc, fr);
                    float upwindElev = Bilerp(elev[sr0 * Width + sc0], elev[sr0 * Width + sc1], elev[sr1 * Width + sc0], elev[sr1 * Width + sc1], fc, fr);

                    float tc = (_tempF[i] - 32f) / 1.8f;
                    float satCap = Math.Clamp(MathF.Exp((tc - 10f) / 22f) * 0.65f, 0.05f, 1.35f);
                    bool ocean = elev[i] <= _seaMeters;

                    // Orographic climb along prevailing wind dumps rain on windward slopes & dries leeward air!
                    float climb = MathF.Max(0f, (elev[i] - upwindElev) / _relief);
                    float orographicDrop = Math.Clamp(climb * 3.8f + rugged[i] * 0.08f, 0f, 0.62f);

                    // Convective rainout in rising belts (ITCZ / storm tracks); suppressed in subtropical subsidence
                    float convRate = Math.Clamp(0.14f + conv[i] * 0.28f, 0.025f, 0.52f);
                    float rainOut = incoming * Math.Clamp(convRate + orographicDrop, 0.02f, 0.78f);
                    // Deep ITCZ / frontal convergence also lifts local moisture directly over coastal/highland basins
                    if (conv[i] > 0.25f)
                        rainOut += (conv[i] - 0.25f) * 0.22f * satCap;

                    // Condensation cap if warm air moved over cold ground/highlands
                    if (incoming - rainOut > satCap)
                        rainOut += (incoming - rainOut - satCap) * 0.65f;

                    float remaining = MathF.Max(0f, incoming - rainOut);
                    if (ocean)
                    {
                        // Ocean evaporation recharges moisture proportional to sea surface warmth
                        float evap = MathF.Max(0f, satCap - remaining) * 0.42f;
                        remaining += evap;
                    }
                    else
                    {
                        // Weak land evapotranspiration recycling
                        remaining += MathF.Max(0f, satCap * 0.35f - remaining) * 0.04f;
                    }

                    nextMoist[i] = remaining;
                    if (step == AdvectSteps - 1)
                        precip[i] = rainOut;
                }
            }
            (moisture, nextMoist) = (nextMoist, moisture);
        }

        // Normalize precipitation into [0, 1] matching Earth biome anchors:
        //  tropical rainforest ~0.90-0.98, temperate forest ~0.65-0.80, grassland ~0.45-0.55, steppe ~0.25-0.35, desert ~0.03-0.12
        for (int i = 0; i < Width * Height; i++)
        {
            float p = precip[i];
            // Soft tone-curve mapping physical rainout rate (~0..0.45) smoothly onto [0..1]
            float norm = 1f - MathF.Exp(-p * 3.85f);
            // Boost slightly in strong convergence and suppress further in arid subsidence cores
            norm = Math.Clamp(norm + conv[i] * 0.14f, 0.02f, 0.98f);
            _rain[i] = norm;
        }
    }

    // =========================================================================================================
    // 4. Climate-Coupled Basin Hydrology (Dry Sub-Sea-Level Deserts + Elevated Above-Sea-Level Lakes/Seas)
    // =========================================================================================================

    private void SolveBasinHydrology(float[] elev, float[] cosLat, float waterAmount)
    {
        DrySubSeaBasinCount = 0;
        ElevatedLakeBasinCount = 0;
        HasVariableWaterLevels = false;
        OceanCoverageFraction = 0f;

        if (!_hasWater || waterAmount <= 0.0005f)
        {
            Array.Fill(_waterLevel, DrySentinel);
            return;
        }

        // Default reference water table is global sea level so normal coasts retain smooth signed shoreline depth gradients.
        // Arid landlocked sub-sea-level basins override to DrySentinel (NaN); perched lakes & endorheic seas override to their basin surface!
        Array.Fill(_waterLevel, _seaMeters);

        // Full Waterworld (100% submerged above highest peak): skip basin carving and mark 100% ocean coverage!
        if (waterAmount >= 0.9995f)
        {
            OceanCoverageFraction = 1f;
            return;
        }

        int n = Width * Height;

        // 4a. Find the largest connected ocean basin below global sea level (global ocean)
        var oceanComp = new int[n];
        Array.Fill(oceanComp, -1);
        var queue = new Queue<int>(n / 2);
        var compSizes = new List<int>();
        var compCells = new List<List<int>>();

        for (int i = 0; i < n; i++)
        {
            if (elev[i] >= _seaMeters || oceanComp[i] >= 0) continue;
            int id = compSizes.Count;
            var list = new List<int>(64);
            oceanComp[i] = id;
            queue.Enqueue(i);
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                list.Add(cur);
                int r = cur / Width, c = cur % Width;
                EnqueueSubSea(r, (c + 1) & (Width - 1), id);
                EnqueueSubSea(r, (c - 1 + Width) & (Width - 1), id);
                if (r + 1 < Height) EnqueueSubSea(r + 1, c, id);
                if (r - 1 >= 0) EnqueueSubSea(r - 1, c, id);
            }
            compSizes.Add(list.Count);
            compCells.Add(list);
        }

        void EnqueueSubSea(int nr, int nc, int id)
        {
            int ni = nr * Width + nc;
            if (elev[ni] < _seaMeters && oceanComp[ni] < 0)
            {
                oceanComp[ni] = id;
                queue.Enqueue(ni);
            }
        }

        int globalOceanId = -1;
        int largestSize = 0;
        for (int id = 0; id < compSizes.Count; id++)
        {
            if (compSizes[id] > largestSize)
            {
                largestSize = compSizes[id];
                globalOceanId = id;
            }
        }

        var isGlobalOcean = new bool[n];
        if (globalOceanId >= 0)
            foreach (int idx in compCells[globalOceanId]) isGlobalOcean[idx] = true;

        // 4b. Evaluate landlocked sub-sea-level basins: arid ones stay DRY DESERT DEPRESSIONS (Death Valley / Qattara)!
        for (int id = 0; id < compSizes.Count; id++)
        {
            if (id == globalOceanId) continue;
            var cells = compCells[id];
            float sumRain = 0f, sumTempF = 0f, minH = float.MaxValue;
            foreach (int idx in cells)
            {
                sumRain += _rain[idx];
                sumTempF += _tempF[idx];
                if (elev[idx] < minH) minH = elev[idx];
            }
            float meanR = sumRain / cells.Count;
            float meanTF = sumTempF / cells.Count;
            float evapDemand = Math.Clamp(0.22f + MathF.Max(0f, meanTF - 32f) / 140f, 0.18f, 0.92f);
            float aridity = meanR / MathF.Max(evapDemand, 0.05f);

            if (aridity < 0.85f)
            {
                foreach (int idx in cells) _waterLevel[idx] = DrySentinel;
                DrySubSeaBasinCount++;
                HasVariableWaterLevels = true;
            }
            else if (aridity < 1.25f)
            {
                float fill = Math.Clamp((aridity - 0.85f) / 0.40f, 0.2f, 0.95f);
                float endorheicLevel = minH + (_seaMeters - minH) * fill;
                var rimFrontier = new List<int>(cells.Count * 2);
                foreach (int idx in cells)
                {
                    _waterLevel[idx] = endorheicLevel;
                    rimFrontier.Add(idx);
                }
                // Dilate endorheic water level onto surrounding dry rim so ocean.vert never stretches a vertical water cliff!
                for (int ring = 0; ring < 3 && rimFrontier.Count > 0; ring++)
                {
                    var nextRim = new List<int>(rimFrontier.Count);
                    foreach (int idx in rimFrontier)
                    {
                        int r = idx / Width, c = idx % Width;
                        void StampRim(int nr, int nc)
                        {
                            int ni = nr * Width + nc;
                            if (!isGlobalOcean[ni] && elev[ni] >= endorheicLevel && _waterLevel[ni] == _seaMeters)
                            {
                                _waterLevel[ni] = endorheicLevel;
                                nextRim.Add(ni);
                            }
                        }
                        StampRim(r, (c + 1) & (Width - 1));
                        StampRim(r, (c - 1 + Width) & (Width - 1));
                        if (r + 1 < Height) StampRim(r + 1, c);
                        if (r - 1 >= 0) StampRim(r - 1, c);
                    }
                    rimFrontier = nextRim;
                }
                HasVariableWaterLevels = true;
            }
        }

        // 4c. Barnes et al. (2014) Priority-Flood for closed highland basins ABOVE global sea level!
        var spillH = new float[n];
        var visited = new bool[n];
        var pq = new PriorityQueue<int, float>(n);

        for (int i = 0; i < n; i++)
        {
            if (isGlobalOcean[i])
            {
                visited[i] = true;
                spillH[i] = _seaMeters;
                pq.Enqueue(i, _seaMeters);
            }
        }
        if (pq.Count == 0)
        {
            int lowest = 0;
            for (int i = 1; i < n; i++) if (elev[i] < elev[lowest]) lowest = i;
            visited[lowest] = true;
            spillH[lowest] = elev[lowest];
            pq.Enqueue(lowest, elev[lowest]);
        }

        while (pq.Count > 0)
        {
            int cur = pq.Dequeue();
            float curSpill = spillH[cur];
            int r = cur / Width, c = cur % Width;
            VisitSpill(r, (c + 1) & (Width - 1), curSpill);
            VisitSpill(r, (c - 1 + Width) & (Width - 1), curSpill);
            if (r + 1 < Height) VisitSpill(r + 1, c, curSpill);
            if (r - 1 >= 0) VisitSpill(r - 1, c, curSpill);
        }

        void VisitSpill(int nr, int nc, float fromSpill)
        {
            int ni = nr * Width + nc;
            if (visited[ni]) return;
            visited[ni] = true;
            float sh = MathF.Max(elev[ni], fromSpill);
            spillH[ni] = sh;
            pq.Enqueue(ni, sh);
        }

        // Group closed highland depressions (elev >= _seaMeters AND spillH > elev + minDepth) into genuine perched lakes/seas.
        // Require substantial enclosed mountain basins (depth >= 4.5% of relief, >= 4 grid cells, humid/cool catchment)
        // so shallow meadow valleys stay dry while true alpine bowls form elevated lakes above global sea level!
        float minLakeDepth = MathF.Max(4.5f, _relief * 0.045f);
        var lakeVisited = new bool[n];
        for (int i = 0; i < n; i++)
        {
            if (lakeVisited[i] || isGlobalOcean[i] || elev[i] < _seaMeters) continue;
            if (spillH[i] - elev[i] < minLakeDepth) continue;

            var basin = new List<int>(16);
            queue.Clear();
            lakeVisited[i] = true;
            queue.Enqueue(i);
            float sumR = 0f, sumLocalTF = 0f, maxSpill = spillH[i], minH = float.MaxValue;
            bool drainsIntoDrySubSea = false;
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                basin.Add(cur);
                sumR += _rain[cur];
                // Highland basins are cooler by elevation lapse rate -> lower evaporation demand (like Lake Titicaca!)
                float aboveSea = MathF.Max(0f, (elev[cur] - _seaMeters) / _relief);
                sumLocalTF += _tempF[cur] - aboveSea * _lapsePerReliefF;
                if (spillH[cur] > maxSpill) maxSpill = spillH[cur];
                if (elev[cur] < minH) minH = elev[cur];

                int r = cur / Width, c = cur % Width;
                EnqueueLake(r, (c + 1) & (Width - 1));
                EnqueueLake(r, (c - 1 + Width) & (Width - 1));
                if (r + 1 < Height) EnqueueLake(r + 1, c);
                if (r - 1 >= 0) EnqueueLake(r - 1, c);
            }

            void EnqueueLake(int nr, int nc)
            {
                int ni = nr * Width + nc;
                if (float.IsNaN(_waterLevel[ni])) { drainsIntoDrySubSea = true; return; }
                if (!lakeVisited[ni] && !isGlobalOcean[ni] && elev[ni] >= _seaMeters && spillH[ni] - elev[ni] >= minLakeDepth * 0.35f)
                {
                    lakeVisited[ni] = true;
                    queue.Enqueue(ni);
                }
            }

            // A slope draining down into a dry sub-sea-level depression is an arid basin wall, NOT a floating highland lake!
            if (drainsIntoDrySubSea || basin.Count < 4) continue;
            float meanR = sumR / basin.Count;
            float meanLocalTF = sumLocalTF / basin.Count;
            float evapDemand = Math.Clamp(0.20f + MathF.Max(0f, meanLocalTF - 32f) / 145f, 0.16f, 0.90f);
            float moistureRatio = meanR / MathF.Max(evapDemand, 0.05f);

            if (moistureRatio >= 0.72f)
            {
                float fill = Math.Clamp((moistureRatio - 0.55f) / 0.55f, 0.35f, 0.90f);
                float lakeLevel = minH + (maxSpill - minH) * fill;
                if (lakeLevel > _seaMeters + 2.5f)
                {
                    var rimFrontier = new List<int>(basin.Count * 2);
                    foreach (int idx in basin)
                    {
                        _waterLevel[idx] = lakeLevel;
                        rimFrontier.Add(idx);
                    }
                    // Dilate the flat lake-level offset 3 cells onto surrounding dry rim terrain (elev >= lakeLevel)
                    // so ocean.vert never linearly interpolates a vertical water cliff across the shoreline!
                    for (int ring = 0; ring < 3 && rimFrontier.Count > 0; ring++)
                    {
                        var nextRim = new List<int>(rimFrontier.Count);
                        foreach (int idx in rimFrontier)
                        {
                            int r = idx / Width, c = idx % Width;
                            void StampRim(int nr, int nc)
                            {
                                int ni = nr * Width + nc;
                                if (!isGlobalOcean[ni] && elev[ni] >= lakeLevel && _waterLevel[ni] == _seaMeters)
                                {
                                    _waterLevel[ni] = lakeLevel;
                                    nextRim.Add(ni);
                                }
                            }
                            StampRim(r, (c + 1) & (Width - 1));
                            StampRim(r, (c - 1 + Width) & (Width - 1));
                            if (r + 1 < Height) StampRim(r + 1, c);
                            if (r - 1 >= 0) StampRim(r - 1, c);
                        }
                        rimFrontier = nextRim;
                    }
                    ElevatedLakeBasinCount++;
                    HasVariableWaterLevels = true;
                }
            }
        }

        // Compute actual area-weighted surface water coverage fraction [0..1]
        double wetArea = 0.0, totalArea = 0.0;
        for (int r = 0; r < Height; r++)
        {
            double w = cosLat[r];
            int rowOff = r * Width;
            for (int c = 0; c < Width; c++)
            {
                int idx = rowOff + c;
                totalArea += w;
                float wl = _waterLevel[idx];
                if (!float.IsNaN(wl) && elev[idx] < wl) wetArea += w;
            }
        }
        OceanCoverageFraction = totalArea > 0.0 ? (float)(wetArea / totalArea) : 0f;
    }

    // =========================================================================================================
    // Helpers
    // =========================================================================================================

    private static void BilinearCoords(in Vector3D<double> direction, out int c0, out int c1, out int r0, out int r1, out float fu, out float fv)
    {
        double u = (Math.Atan2(direction.Z, direction.X) / Math.Tau + 0.5) * Width - 0.5;
        double v = (Math.Asin(Math.Clamp(direction.Y, -1.0, 1.0)) / Math.PI + 0.5) * Height - 0.5;
        int col = (int)Math.Floor(u);
        int row = (int)Math.Floor(v);
        fu = (float)(u - col);
        fv = Math.Clamp((float)(v - row), 0f, 1f);
        c0 = (col % Width + Width) % Width;
        c1 = (c0 + 1) % Width;
        r0 = Math.Clamp(row, 0, Height - 1);
        r1 = Math.Clamp(row + 1, 0, Height - 1);
    }

    private static float Bilerp(float v00, float v10, float v01, float v11, float fu, float fv) =>
        (v00 + (v10 - v00) * fu) * (1f - fv) + (v01 + (v11 - v01) * fu) * fv;

    private static double AreaWeightedMean(float[] grid, float[] cosLat)
    {
        double sum = 0.0, wSum = 0.0;
        for (int r = 0; r < Height; r++)
        {
            double w = cosLat[r];
            int rowOff = r * Width;
            for (int c = 0; c < Width; c++)
            {
                sum += grid[rowOff + c] * w;
                wSum += w;
            }
        }
        return wSum > 0.0 ? sum / wSum : 0.0;
    }
}

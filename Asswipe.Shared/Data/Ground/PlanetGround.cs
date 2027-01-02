using System.Collections.Concurrent;
using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Prototypes.Ground;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ground;

/// <summary>
/// The ground of a planet: how high it is in any direction from the planet's middle. It is worked out the same way for the eye, the
/// feet and the server, from nothing but the planet's own settings, so nobody has to send or save it.
/// <para>Continents and mountain ranges come from a small map that is made once. Hills and bumps are added on top, down to a few
/// metres. What is stood on is that ground at points a metre apart (<see cref="Step"/>) with flat triangles between them, and the
/// nearest drawn ground and the physics use the same points.</para>
/// </summary>
public sealed class PlanetGround
{
    /// <summary>Points along a tile of the ground that is stood on.</summary>
    public const int TilePoints = 32;
    private const int TilesKept = 2048;
    /// <summary>Less than this high over the ground (m) a ray goes by the points that are stood on.</summary>
    private const double Near = 16;

    private readonly GroundRulesPrototype _rules;
    private readonly GroundPoint[] _map;
    private readonly float[] _rugged;
    private readonly int _width, _high;
    private readonly float _relief, _sea;
    private readonly uint _seed;
    private readonly (double Size, float Steep)[] _hills;
    private ConcurrentDictionary<long, float[]> _tiles = new(), _older = new();

    private sealed class GradeGroup
    {
        public readonly Vector3D<double> Dir;
        public readonly double MinDot;
        public readonly TerrainGradePad[] Pads; // sorted by Priority ascending

        public GradeGroup(TerrainGradePad[] pads, double planetRadius)
        {
            Pads = pads;
            Array.Sort(Pads, (a, b) => a.Priority.CompareTo(b.Priority));
            Vector3D<double> sum = default;
            for (int i = 0; i < pads.Length; i++) sum += pads[i].CenterDir;
            Dir = sum.LengthSquared > 1e-12 ? Vector3D.Normalize(sum) : Vector3D<double>.UnitY;
            double maxAngle = 0.0;
            for (int i = 0; i < pads.Length; i++)
            {
                double dot = Math.Clamp(Vector3D.Dot(Dir, pads[i].CenterDir), -1.0, 1.0);
                double a = Math.Acos(dot) + (pads[i].OuterRadius + 6.0) / Math.Max(planetRadius, 10.0);
                if (a > maxAngle) maxAngle = a;
            }
            MinDot = maxAngle >= Math.PI * 0.5 ? -1.0 : Math.Cos(maxAngle);
        }
    }

    private readonly object _gradeLock = new();
    private readonly Dictionary<int, TerrainGradePad[]> _gradeOwners = new();
    private volatile GradeGroup[] _gradeGroups = Array.Empty<GradeGroup>();
    private volatile int _gradeVersion;

    /// <summary>Monotonic revision incremented whenever terrain grading pads are added, updated, or removed.</summary>
    public int GradeVersion => _gradeVersion;

    public double Radius { get; }

    /// <summary>How many steps the ground that is stood on has along a side of the cube. It is a whole power of two times
    /// <see cref="TilePoints"/>.</summary>
    public int Steps { get; }

    /// <summary>How often a side is cut in half to get tiles.</summary>
    public int Levels { get; }

    /// <summary>The highest and lowest the ground can be, over the radius (m).</summary>
    public float Highest { get; }
    public float Lowest { get; }

    /// <summary>Space-derived deterministic global climate and basin hydrology map for this planet.</summary>
    public PlanetClimate Climate { get; }

    /// <summary>Resolved physical ocean surface elevation (m over radius) computed from the planet's water volume percentage, or <c>Lowest - 100</c> when bone-dry.</summary>
    public float SeaLevelMeters { get; }

    /// <summary>Resolved sea level as a ratio of <c>MaxElevationInMeters</c> (passed to terrain shaders and RT look tables).</summary>
    public float SeaLevelRatio { get; }

    public PlanetGround(double radius, float relief, float seaLevel, int plates, int cells, int seed, GroundRulesPrototype rules, ClimateInputs? climate = null)
    {
        (Radius, _relief, _sea, _rules, _seed) = (Math.Max(radius, 10.0), relief, seaLevel, rules, (uint)seed * 0x9E3779B9u);
        double side = Radius * Math.PI / 2;
        Levels = Math.Clamp((int)Math.Round(Math.Log2(side / (Math.Max(rules.Step, 0.1f) * TilePoints))), 0, 24);
        Steps = TilePoints << Levels;

        _width = Math.Clamp(rules.MapWidth, 64, 8192) & ~1;
        _high = _width / 2;
        _map = new GroundPoint[_width * _high];
        _rugged = new float[_width * _high];
        var plan = new PlatePlan(plates, cells, seaLevel, Radius, seed, rules);
        float highest = 0f;
        var tops = new float[_high];
        Parallel.For(0, _high, row =>
        {
            double latitude = ((row + 0.5) / _high - 0.5) * Math.PI;
            for (int column = 0; column < _width; column++)
            {
                double longitude = (column + 0.5) / _width * Math.Tau - Math.PI;
                var crust = plan.At(new Vector3((float)(Math.Cos(latitude) * Math.Cos(longitude)), (float)Math.Sin(latitude), (float)(Math.Cos(latitude) * Math.Sin(longitude))));
                _map[row * _width + column] = new GroundPoint(crust.Height * relief, 0f, 0f);
                _rugged[row * _width + column] = crust.Rugged;
                tops[row] = MathF.Max(tops[row], crust.Height * relief);
            }
        });
        highest = tops.Max();

        // Hills start where the map gets too coarse, and each kind is half the size of the last.
        var hills = new List<(double, float)>();
        for (double size = Radius * Math.Tau / _width * 6; size >= rules.Smallest; size *= 0.5) hills.Add((size, size < rules.BumpsBelow ? rules.BumpSteepness : 0f));
        _hills = hills.ToArray();
        float most = 0f;
        foreach (var (size, steep) in _hills) most += MathF.Min((float)size * MathF.Max(steep, rules.Rugged), relief * rules.HillShare);
        float coastPad = seaLevel > 0f ? MathF.Min(8f, relief * 0.08f) : 0f;
        (Highest, Lowest) = (highest * 1.1f + most + coastPad, -most - relief * 0.1f - coastPad);

        // Solve deterministic planetary climate & basin hydrology from orbital/stellar inputs and plate topography (~5-10 ms once off-thread)
        var climateInputs = climate ?? ClimateInputs.EarthLike(seaLevel);
        Climate = new PlanetClimate(climateInputs, dir => Map(dir), relief, seaLevel, _seed);
        SeaLevelMeters = Climate.HasWater ? Climate.ResolvedSeaMeters : (Lowest - 100f);
        SeaLevelRatio = SeaLevelMeters / MathF.Max(_relief, 1f);
    }

    /// <summary>The ground in a direction from the middle of the planet, a unit vector. <paramref name="smallest"/> leaves out hills
    /// smaller than that (m), for ground that is drawn too coarsely to show them.</summary>
    public GroundPoint At(in Vector3D<double> direction, double smallest = 0)
    {
        float height = HeightOf(direction, out float rugged, smallest);
        Climate.Sample(direction, height, rugged, out float rain, out float warmth, out _);
        return new GroundPoint(height, rain, warmth);
    }

    /// <summary>Annual mean surface temperature (°C) at unit direction <paramref name="direction"/> and surface or specified elevation.</summary>
    public float TemperatureCelsiusAt(in Vector3D<double> direction, float? heightMeters = null) =>
        Climate.TemperatureCelsiusAt(direction, heightMeters ?? HeightOf(direction));

    /// <summary>Annual mean surface temperature (°F) at unit direction <paramref name="direction"/>.</summary>
    public float TemperatureFahrenheitAt(in Vector3D<double> direction, float? heightMeters = null) =>
        Climate.TemperatureFahrenheitAt(direction, heightMeters ?? HeightOf(direction));

    /// <summary>Local basin water surface elevation (m over radius), or <see cref="float.NaN"/> inside arid dry basins (including sub-sea-level deserts).</summary>
    public float WaterLevelAt(in Vector3D<double> direction) => Climate.WaterLevelAt(direction);

    /// <summary>Local water depth (m) at unit direction <paramref name="direction"/> (&gt; 0 underwater, &lt;= 0 dry).</summary>
    public float WaterDepthAt(in Vector3D<double> direction, float? heightMeters = null) =>
        Climate.WaterDepthAt(direction, heightMeters ?? HeightOf(direction));

    /// <summary>Effective elevation for <c>terrain.frag</c> shoreline/seabed masking across dry sub-sea-level basins and elevated highland seas.</summary>
    public float EffectiveHeightForTerrainShader(in Vector3D<double> direction, float heightMeters) =>
        Climate.EffectiveHeightForTerrainShader(direction, heightMeters);

    /// <summary>Replaces all terrain grading pads owned by <paramref name="ownerId"/> and invalidates cached ground tiles.</summary>
    public void SetGradePads(int ownerId, IReadOnlyList<TerrainGradePad> pads)
    {
        if (pads == null || pads.Count == 0)
        {
            ClearGradePads(ownerId);
            return;
        }
        var copy = new TerrainGradePad[pads.Count];
        for (int i = 0; i < pads.Count; i++) copy[i] = pads[i];
        lock (_gradeLock)
        {
            _gradeOwners[ownerId] = copy;
            RebuildGradeSnapshotLocked();
        }
    }

    /// <summary>Removes all terrain grading pads owned by <paramref name="ownerId"/> and invalidates cached ground tiles.</summary>
    public void ClearGradePads(int ownerId)
    {
        lock (_gradeLock)
        {
            if (!_gradeOwners.Remove(ownerId)) return;
            RebuildGradeSnapshotLocked();
        }
    }

    private void RebuildGradeSnapshotLocked()
    {
        if (_gradeOwners.Count == 0)
        {
            _gradeGroups = Array.Empty<GradeGroup>();
        }
        else
        {
            var groups = new GradeGroup[_gradeOwners.Count];
            int idx = 0;
            foreach (var kv in _gradeOwners)
                groups[idx++] = new GradeGroup(kv.Value, Radius);
            _gradeGroups = groups;
        }
        // Clear cached tile heights atomically so Underfoot/HeightAt/Raycasts immediately reflect graded cuts
        _tiles = new ConcurrentDictionary<long, float[]>();
        _older = new ConcurrentDictionary<long, float[]>();
        Interlocked.Increment(ref _gradeVersion);
    }

    /// <summary>Unmodified natural height of <see cref="At"/> (m over the radius), ignoring any settlement or stamp grading pads.</summary>
    public float RawHeightOf(in Vector3D<double> direction) => RawHeightOf(direction, out _);

    /// <summary>Only the height of <see cref="At"/> (m over the radius), including any cut-and-fill grading pads.</summary>
    public float HeightOf(in Vector3D<double> direction) => HeightOf(direction, out _);

    private float HeightOf(in Vector3D<double> direction, out float rugged, double smallest = 0)
    {
        float height = RawHeightOf(direction, out rugged, smallest);
        var groups = _gradeGroups;
        if (groups.Length > 0)
            height = ApplyGradePads(direction, height, groups);
        return height;
    }

    private float ApplyGradePads(in Vector3D<double> direction, float naturalHeight, GradeGroup[] groups)
    {
        double h = naturalHeight;
        for (int gi = 0; gi < groups.Length; gi++)
        {
            var grp = groups[gi];
            if (Vector3D.Dot(direction, grp.Dir) < grp.MinDot) continue;

            var pads = grp.Pads;
            int i = 0;
            while (i < pads.Length)
            {
                byte prio = pads[i].Priority;
                double sumW = 0.0;
                double sumWH = 0.0;
                double maxW = 0.0;
                while (i < pads.Length && pads[i].Priority == prio)
                {
                    if (pads[i].TryEvaluate(direction, Radius, out double padH, out double w))
                    {
                        // Full inside a pad, so the bank of a neighbor cannot tilt the flat ground of this one.
                        double clampedW = Math.Clamp(w, 0.0, 1.0);
                        double share = clampedW / (1.0 - clampedW + 1e-6);
                        sumW += share;
                        sumWH += share * padH;
                        if (clampedW > maxW) maxW = clampedW;
                    }
                    i++;
                }
                if (sumW > 1e-6)
                {
                    double target = sumWH / sumW;
                    h += (target - h) * maxW;
                }
            }
        }
        return (float)h;
    }

    private float RawHeightOf(in Vector3D<double> direction, out float rugged, double smallest = 0)
    {
        (float land, rugged) = Map(direction);
        var from = direction * Radius;
        float height = land;
        Vector3 slope = Vector3.Zero;
        float steepness = _rules.Plain + (_rules.Rugged - _rules.Plain) * rugged;
        // The sea floor is smoother.
        float calm = Math.Clamp((land - _sea * _relief) / (0.08f * _relief + 1f) * 0.5f + 0.75f, 0.3f, 1f);
        for (int i = 0; i < _hills.Length; i++)
        {
            var (size, own) = _hills[i];
            if (size < smallest) break;
            float high = MathF.Min((float)size * (own > 0f ? own : steepness), _relief * _rules.HillShare) * calm;
            float bump = GroundNoise.At(from / size, _seed ^ (uint)i * 0x1F35u, out var rise);
            // In the mountains hills have sharp crests.
            float crest = 0.6f - 2f * MathF.Abs(bump);
            float shape = bump + (crest - bump) * rugged * (own > 0f ? 0f : 0.7f);
            slope += rise * (float)(high / size);
            height += shape * high / (1f + slope.LengthSquared() * _rules.Erosion * 10f);
        }

        // Geomorphic coastline shaping (O(1), C-infinity, exact zero-crossing at sea level, fine/medium LOD only):
        // sheltered/low-ruggedness bays form gentle sandy beach foreshores & nearshore shelves,
        // while exposed/rugged headlands form wave-cut submerged benches below steep coastal cliffs.
        if (_sea > 0f && Climate != null && Climate.HasWater && smallest <= 16.0)
        {
            float seaM = SeaLevelMeters;
            float rel = height - seaM;
            float band = MathF.Min(13.5f, _relief * 0.18f);
            if (MathF.Abs(rel) < band)
            {
                float u = rel / band;
                float env = (1f - u * u);
                env *= env;

                // Regional coastline character (LOD-independent: ~65% sandy bays/beaches, ~35% dramatic rocky headlands/cliffs)
                float headNoise = GroundNoise.At(direction * 22.0, _seed ^ 0xC0A5u) * 0.5f + 0.5f;
                float cliffRaw = Math.Clamp(rugged * 0.65f + (headNoise - 0.55f) * 1.65f, 0f, 1f);
                float cliff = cliffRaw * cliffRaw * (3f - 2f * cliffRaw);

                // Depositional sandy beach: gentler foreshore slope right around waterline (-4.5m..+4.5m)
                float beachScale = MathF.Min(4.5f, band * 0.36f);
                float beachDelta = -0.32f * rel * MathF.Exp(-(rel * rel) / (beachScale * beachScale));

                // Erosional rocky headland: submerged wave-cut shelf below 0m, steep coastal bluff rising above 0m
                float shelfScale = MathF.Min(3.2f, band * 0.26f);
                float cliffScale = MathF.Min(7.2f, band * 0.55f);
                float wAbove = 0.5f + 0.5f * MathF.Tanh(rel * 1.4f);
                float shelfDelta = -0.30f * rel * MathF.Exp(-(rel * rel) / (shelfScale * shelfScale));
                float bluffDelta = 0.72f * rel * MathF.Exp(-(rel * rel) / (cliffScale * cliffScale));
                float cliffDelta = shelfDelta + (bluffDelta - shelfDelta) * wAbove;

                height += env * (beachDelta + (cliffDelta - beachDelta) * cliff);
            }
        }
        return height;
    }

    private (float Land, float Rugged) Map(in Vector3D<double> direction)
    {
        double u = (Math.Atan2(direction.Z, direction.X) / Math.Tau + 0.5) * _width - 0.5, v = (Math.Asin(Math.Clamp(direction.Y, -1.0, 1.0)) / Math.PI + 0.5) * _high - 0.5;
        int column = (int)Math.Floor(u), row = (int)Math.Floor(v);
        float fu = (float)(u - column), fv = (float)(v - row);
        Span<float> across = stackalloc float[4], down = stackalloc float[4];
        Weights(fu, across);
        Weights(fv, down);
        float land = 0f, rugged = 0f;
        for (int y = 0; y < 4; y++)
        {
            int r = row + y - 1, turn = 0;
            // Past a pole it goes on down the other side.
            if (r < 0) (r, turn) = (-1 - r, _width / 2);
            else if (r >= _high) (r, turn) = (2 * _high - 1 - r, _width / 2);
            for (int x = 0; x < 4; x++)
            {
                int c = (column + x - 1 + turn + _width * 2) % _width, at = r * _width + c;
                float share = across[x] * down[y];
                land += _map[at].Height * share;
                rugged += _rugged[at] * share;
            }
        }
        return (land, Math.Clamp(rugged, 0f, 1f));
    }

    /// <summary>A smooth curve through four points (cubic B-spline).</summary>
    private static void Weights(float t, Span<float> w)
    {
        float back = 1f - t;
        w[0] = back * back * back / 6f;
        w[1] = (4f - 6f * t * t + 3f * t * t * t) / 6f;
        w[2] = (4f - 6f * back * back + 3f * back * back * back) / 6f;
        w[3] = t * t * t / 6f;
    }

    // =========================================================================================================
    // What is stood on
    // =========================================================================================================

    /// <summary>Which way a point of the ground is: <paramref name="x"/> and <paramref name="y"/> count steps along a side.</summary>
    public Vector3D<double> Direction(int side, int x, int y) => CubeSphere.Direction(side, x * 2.0 / Steps - 1, y * 2.0 / Steps - 1);

    /// <summary>The height at a point of the ground (m over the radius).</summary>
    public float HeightAt(int side, int x, int y)
    {
        int tileX = Math.Min(x / TilePoints, (1 << Levels) - 1), tileY = Math.Min(y / TilePoints, (1 << Levels) - 1);
        return HeightIn(TileAt(side, tileX, tileY), side, tileX, tileY, x, y);
    }

    private float[] TileAt(int side, int tileX, int tileY) => Tile(Key(side, tileX, tileY));

    private static long Key(int side, int tileX, int tileY) => ((long)side << 50) | (long)tileX << 25 | (uint)tileY;

    private float HeightIn(float[] tile, int side, int tileX, int tileY, int x, int y)
    {
        ref float height = ref tile[(y - tileY * TilePoints) * (TilePoints + 1) + x - tileX * TilePoints];
        // Two threads may both work it out, and get the same.
        if (float.IsNaN(height)) height = HeightOf(Direction(side, x, y));
        return height;
    }

    private float[] Tile(long key)
    {
        if (_tiles.TryGetValue(key, out var tile)) return tile;
        if (!_older.TryGetValue(key, out tile))
        {
            tile = new float[(TilePoints + 1) * (TilePoints + 1)];
            Array.Fill(tile, float.NaN);
        }
        // The ones nobody asked for in a while are forgotten.
        if (_tiles.Count >= TilesKept) (_older, _tiles) = (_tiles, new());
        return _tiles.GetOrAdd(key, tile);
    }

    // Within one cube face the projected box is bounded by its corners. A triangle
    // cannot rise above its highest vertex. Fall back to rays at seams and for wide boxes.
    public bool MayReach(ReadOnlySpan<Vector3D<double>> corners, double low)
    {
        int face = -1, minX = Steps, minY = Steps, maxX = 0, maxY = 0;
        foreach (var corner in corners)
        {
            if (corner.LengthSquared < 1) return true;
            var (side, x, y) = Square(Vector3D.Normalize(corner), out _, out _);
            if (face >= 0 && side != face) return true;
            face = side;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }
        if (face < 0 || maxX - minX > 4 || maxY - minY > 4) return true;
        for (int y = minY; y <= maxY + 1; y++)
            for (int x = minX; x <= maxX + 1; x++)
                if (HeightAt(face, x, y) + 0.01 >= low) return true;
        return false;
    }

    /// <summary>The height underfoot (m over the radius), on the flat triangles between the points.</summary>
    public float Underfoot(in Vector3D<double> direction)
    {
        var (side, x, y) = Square(direction, out float fx, out float fy);
        // A tile has the points of all its squares.
        int tileX = x / TilePoints, tileY = y / TilePoints;
        var tile = TileAt(side, tileX, tileY);
        float across = HeightIn(tile, side, tileX, tileY, x + 1, y), up = HeightIn(tile, side, tileX, tileY, x, y + 1);
        return fx + fy <= 1f
            ? HeightIn(tile, side, tileX, tileY, x, y) is var near ? near + (across - near) * fx + (up - near) * fy : 0f
            : HeightIn(tile, side, tileX, tileY, x + 1, y + 1) is var far ? far + (up - far) * (1f - fx) + (across - far) * (1f - fy) : 0f;
    }

    /// <summary><see cref="Underfoot"/>, if all its points are remembered.</summary>
    private float? Known(in Vector3D<double> direction)
    {
        var (side, x, y) = Square(direction, out _, out _);
        int tileX = x / TilePoints, tileY = y / TilePoints;
        if (!_tiles.TryGetValue(Key(side, tileX, tileY), out var tile)) return null;
        int at = (y - tileY * TilePoints) * (TilePoints + 1) + x - tileX * TilePoints;
        if (float.IsNaN(tile[at] + tile[at + 1] + tile[at + TilePoints + 1] + tile[at + TilePoints + 2])) return null;
        return Underfoot(direction);
    }

    private (int Side, int X, int Y) Square(in Vector3D<double> direction, out float fx, out float fy)
    {
        var (side, x, y) = CubeSphere.Place(direction);
        double px = (x + 1) * 0.5 * Steps, py = (y + 1) * 0.5 * Steps;
        int cx = Math.Clamp((int)Math.Floor(px), 0, Steps - 1), cy = Math.Clamp((int)Math.Floor(py), 0, Steps - 1);
        (fx, fy) = (Math.Clamp((float)(px - cx), 0f, 1f), Math.Clamp((float)(py - cy), 0f, 1f));
        return (side, cx, cy);
    }

    /// <summary>Which way the ground underfoot faces.</summary>
    public Vector3 Facing(in Vector3D<double> direction)
    {
        var (side, x, y) = Square(direction, out float fx, out float fy);
        Vector3D<double> Corner(int cx, int cy) => Direction(side, cx, cy) * (Radius + HeightAt(side, cx, cy));
        var across = Corner(x + 1, y);
        var up = Corner(x, y + 1);
        var third = fx + fy <= 1f ? Corner(x, y) : Corner(x + 1, y + 1);
        var facing = Vector3D.Cross(across - third, up - third);
        return Vector3D.Normalize(Vector3D.Dot(facing, direction) < 0 ? -facing : facing).ToFloat();
    }

    /// <summary>
    /// Where a ray meets the ground from above. Everything is from the middle of the planet, and <paramref name="way"/> is a unit
    /// vector. A ray that begins under the ground meets nothing.
    /// </summary>
    public bool Ray(in Vector3D<double> from, in Vector3D<double> way, double reach, out double distance, out Vector3 facing)
    {
        (distance, facing) = (0, Vector3.UnitY);
        // The points that are stood on are remembered and the hills are not, so near the ground only those are asked.
        double Over(double at, Vector3D<double> from, Vector3D<double> way, double before)
        {
            var p = from + way * at;
            double far = p.Length;
            if (far < 1) return -Radius;
            double sky = far - Radius - Highest;
            if (sky > 50) return sky;
            var direction = p / far;
            // Whoever walks here has had the points under it worked out already.
            // Short suspension and hull probes always use the collision triangles.
            // A partially cached triangle otherwise resamples procedural terrain on every ray.
            if (reach <= Near / 2) return far - Radius - Underfoot(direction);
            if (before > Near && Known(direction) is { } known && far - Radius - known is var close && close <= Near / 2) return close;
            if (before > Near && far - Radius - HeightOf(direction) is var over && over > Near / 2) return over;
            return far - Radius - Underfoot(direction);
        }
        double here = 0, high = Over(0, from, way, double.MaxValue);
        if (!double.IsFinite(high) || high < 0 || !double.IsFinite(reach) || reach <= 0) return false;
        int steps = 0;
        while (here < reach && ++steps <= 2048)
        {
            // No slope is steeper than this allows for, or it is a crag thinner than the step.
            double next = Math.Min(reach, here + Math.Max(0.25, high * 0.45)), then = Over(next, from, way, high);
            if (!double.IsFinite(then)) return false;
            if (then < 0)
            {
                for (int i = 0; i < 24 && next - here > 1e-5; i++)
                {
                    double middle = (here + next) / 2;
                    if (Over(middle, from, way, 0) >= 0) here = middle; else next = middle;
                }
                distance = next;
                facing = Facing(Vector3D.Normalize(from + way * next));
                return true;
            }
            // Going up and away over the highest peak: nothing more to meet.
            if (then > Highest - Lowest + 50 && Vector3D.Dot(from + way * next, way) >= 0) return false;
            (here, high) = (next, then);
        }
        return false;
    }
}

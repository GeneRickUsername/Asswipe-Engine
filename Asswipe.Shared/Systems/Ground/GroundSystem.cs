using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Ground;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Ground;

/// <summary>Has the ground of every planet, and answers rays against it for everyone who asks what is solid.</summary>
public sealed class GroundSystem : EntitySystem, IGroundQuery
{
    private readonly record struct BaseShape(float Radius, float Relief, float Sea, int Plates, int Cells, int Seed);
    private readonly record struct Shape(float Radius, float Relief, float Sea, int Plates, int Cells, int Seed, ulong ClimateFingerprint);

    private readonly record struct CachedPlanet(Entity Entity, PlanetComponent Comp, PlanetFrame Frame, Vector3D<double> Pos, int Slot, PlanetGround? Ground);

    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private SolarSystemSystem _solar = default!;

    private static readonly QueryDescription Planets = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();
    private static readonly QueryDescription SkyPlaces = new QueryDescription().WithAll<SkyPlaceComponent>();
    private static readonly QueryDescription FoliageZonesQuery = new QueryDescription().WithAll<FoliageZoneComponent, TransformComponent>();
    private static readonly QueryDescription StampsQuery = new QueryDescription().WithAll<LevelStampComponent, LevelStampStateComponent>();

    private readonly Dictionary<Shape, Task<PlanetGround>> _grounds = new();
    private readonly Dictionary<BaseShape, ClimateInputs> _planetClimates = new();
    private readonly Dictionary<int, FoliageOverrideStore> _foliageOverrides = new();
    private readonly List<CachedPlanet> _cachedPlanets = new(4);
    private bool _planetsCached;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem() => Core.Ground = this;

    public override void Update(float deltaTime) => RefreshPlanets();

    [Event]
    public void OnMapUnloaded(ref Asswipe.Shared.Maps.MapUnloadedEvent ev)
    {
        _planetsCached = false;
        _cachedPlanets.Clear();
        _planetClimates.Clear();
    }

    private void RefreshPlanetClimates()
    {
        _planetClimates.Clear();
        Core.World.Query(in Planets, (Entity e, ref PlanetComponent planet, ref TransformComponent _) =>
        {
            var climate = ResolveClimateInputs(e, planet);
            if (climate != null)
                _planetClimates[new BaseShape(planet.Radius, planet.MaxElevationInMeters, planet.WaterLevelRatio, planet.TectonicPointCount, planet.PlateCellCount, planet.Seed)] = climate;
        });
    }

    private void RefreshPlanets()
    {
        _planetsCached = true;
        _cachedPlanets.Clear();
        _planetClimates.Clear();
        var pending = new List<(Entity Entity, PlanetComponent Comp, TransformComponent Trans)>(4);
        Core.World.Query(in Planets, (Entity e, ref PlanetComponent planet, ref TransformComponent t) =>
        {
            var climate = ResolveClimateInputs(e, planet);
            if (climate != null)
                _planetClimates[new BaseShape(planet.Radius, planet.MaxElevationInMeters, planet.WaterLevelRatio, planet.TectonicPointCount, planet.PlateCellCount, planet.Seed)] = climate;
            pending.Add((e, planet, t));
        });
        for (int i = 0; i < pending.Count; i++)
        {
            var (e, planet, t) = pending[i];
            _cachedPlanets.Add(new CachedPlanet(e, planet, FrameOf(t), t.Position, _spaces.SlotOf(e), Soon(planet)));
        }
    }

    private ClimateInputs? ResolveClimateInputs(Entity planetEntity, in PlanetComponent planet)
    {
        AtmosphereComponent? air = planetEntity.Has<AtmosphereComponent>() ? planetEntity.Get<AtmosphereComponent>() : null;
        if (planetEntity.Has<SolarBodyComponent>())
        {
            string bodyName = planetEntity.Get<SolarBodyComponent>().Body;
            if (!string.IsNullOrWhiteSpace(bodyName))
            {
                int slot = _spaces.SlotOf(planetEntity);
                var place = _solar.PlaceOf(slot);
                if (place == Entity.Null && slot != 0) place = _solar.PlaceOf(0);
                // During Frame-0 MapInit before SpaceSystem.Look() populates slot->entity, query SkyPlace directly
                // so PlanetGround never kicks off a throwaway default-climate build followed by a rebuild on Frame 1!
                if (place == Entity.Null)
                {
                    Entity found = Entity.Null;
                    Core.World.Query(in SkyPlaces, (Entity se) => { if (found == Entity.Null) found = se; });
                    place = found;
                }
                if (place != Entity.Null && _solar.Find(place.Get<SkyPlaceComponent>()) is { } sys)
                {
                    int idx = sys.IndexOf(bodyName);
                    if (idx >= 0)
                        return ClimateInputs.FromSolarSystem(sys, idx, air, planet.WaterLevelRatio);
                }
            }
        }
        // Non-solar planet with explicit airless/atmosphere setting
        if (!air.HasValue && planet.WaterLevelRatio <= 0f)
            return ClimateInputs.EarthLike(0f);
        return null;
    }

    /// <summary>The ground of a planet. It takes a moment the first time.</summary>
    public PlanetGround Of(in PlanetComponent planet) => Make(planet).GetAwaiter().GetResult();

    /// <summary>The same for who can wait: null while another thread still works it out.</summary>
    public PlanetGround? Soon(in PlanetComponent planet) => Make(planet) is { IsCompleted: true } made ? made.GetAwaiter().GetResult() : null;

    private Task<PlanetGround> Make(in PlanetComponent planet)
    {
        var baseShape = new BaseShape(planet.Radius, planet.MaxElevationInMeters, planet.WaterLevelRatio, planet.TectonicPointCount, planet.PlateCellCount, planet.Seed);
        if (!_planetsCached)
        {
            RefreshPlanets();
        }
        else if (!_planetClimates.ContainsKey(baseShape))
        {
            // A planet was just spawned or modified (e.g. map load / editor edit) before GroundSystem.Update ran this frame:
            // resolve its space climate synchronously without re-entering Make() so GroundDrawSystem & SettlementSystem
            // always receive the exact same PlanetGround instance!
            RefreshPlanetClimates();
        }
        _planetClimates.TryGetValue(baseShape, out var climate);
        ulong fp = climate?.Fingerprint ?? 0UL;
        var shape = new Shape(planet.Radius, planet.MaxElevationInMeters, planet.WaterLevelRatio, planet.TectonicPointCount, planet.PlateCellCount, planet.Seed, fp);
        if (_grounds.TryGetValue(shape, out var known)) return known;
        var rules = Proto.TryIndex<GroundRulesPrototype>(GroundRulesPrototype.DefaultId) ?? new GroundRulesPrototype();
        return _grounds[shape] = Task.Run(() => new PlanetGround(shape.Radius, shape.Relief, shape.Sea, shape.Plates, shape.Cells, shape.Seed, rules, climate));
    }

    public static PlanetFrame FrameOf(in TransformComponent planet) => new(planet.Position, planet.Rotation);

    /// <summary>The planet whose ground is nearest to a point in the same space, and how it lies.</summary>
    public Entity Nearest(in Vector3D<double> at, out PlanetFrame frame)
    {
        if (!_planetsCached) RefreshPlanets();
        var (found, lies, best) = (Entity.Null, default(PlanetFrame), double.MaxValue);
        int slot = _spaces.SlotAt(at);
        for (int i = 0; i < _cachedPlanets.Count; i++)
        {
            var cp = _cachedPlanets[i];
            if (cp.Slot != slot || !SkeletonHierarchy.IsAlive(cp.Entity)) continue;
            double over = Vector3D.Distance(at, cp.Pos) - cp.Comp.Radius;
            if (over < best) (found, lies, best) = (cp.Entity, cp.Frame, over);
        }
        frame = lies;
        return found;
    }

    /// <summary>What the ground of the nearest planet is covered with at a place on it. Null without a planet, or while its ground isn't worked out yet.</summary>
    /// <param name="normal">The way the ground faces there.</param>
    public GroundLayer? CoverAt(in Vector3D<double> at, Vector3 normal)
    {
        if (Nearest(at, out var frame) is var planet && planet == Entity.Null) return null;
        var settings = planet.Get<PlanetComponent>();
        if (Soon(settings) is not { } ground) return null;
        var up = Vector3D.Normalize(frame.In(at));
        var point = ground.At(up);
        float depth = ground.WaterDepthAt(up, point.Height);
        float under = depth / MathF.Max(settings.MaxElevationInMeters, 1f);
        return GroundCover.Of(point, Vector3.Dot(frame.OutWay(up).ToFloat(), normal), under, settings.BiomeList.Select(id => Proto.Index<BiomePrototype>(id.Id!)));
    }

    private bool TryNearestCached(in Vector3D<double> at, out CachedPlanet found)
    {
        if (!_planetsCached) RefreshPlanets();
        found = default;
        double best = double.MaxValue;
        bool any = false;
        int slot = _spaces.SlotAt(at);
        for (int i = 0; i < _cachedPlanets.Count; i++)
        {
            var cp = _cachedPlanets[i];
            if (cp.Slot != slot || !SkeletonHierarchy.IsAlive(cp.Entity)) continue;
            double over = Vector3D.Distance(at, cp.Pos) - cp.Comp.Radius;
            if (over < best) { found = cp; best = over; any = true; }
        }
        return any;
    }

    public bool MayHitGround(in Vector3D<double> center, Vector3 half)
    {
        if (!TryNearestCached(center, out var cp)) return false;
        var ground = cp.Ground ?? Soon(cp.Comp);
        if (ground == null) return true;
        var relative = center - cp.Pos;
        var closest = new Vector3D<double>(Math.Max(0, Math.Abs(relative.X) - half.X),
            Math.Max(0, Math.Abs(relative.Y) - half.Y), Math.Max(0, Math.Abs(relative.Z) - half.Z));
        double low = closest.Length - ground.Radius;
        if (low > ground.Highest + 0.01) return false;
        Span<Vector3D<double>> corners = stackalloc Vector3D<double>[8];
        for (int i = 0; i < 8; i++)
            corners[i] = cp.Frame.In(center + new Vector3D<double>((i & 1) == 0 ? half.X : -half.X,
                (i & 2) == 0 ? half.Y : -half.Y, (i & 4) == 0 ? half.Z : -half.Z));
        return ground.MayReach(corners, low);
    }

    public bool Raycast(in Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit)
    {
        hit = default;
        if (maxDistance <= 0f) return false;
        if (!TryNearestCached(origin, out var cp)) return false;
        var frame = cp.Frame;
        var localOrigin = frame.In(origin);
        var localDir = Vector3D.Normalize(frame.InWay(direction.ToDouble()));
        // Fast reject: short rays aimed upward or horizontally well above the planet surface (headroom/wall/depenetrate probes) cannot hit the ground.
        double originLen = localOrigin.Length;
        var groundSoon = cp.Ground ?? Soon(cp.Comp);
        if (maxDistance < 6f && originLen > 1.0 && groundSoon != null)
        {
            double alt = originLen - groundSoon.Radius;
            var upDir = localOrigin / originLen;
            double upDot = Vector3D.Dot(upDir, localDir);
            if (alt > groundSoon.Lowest)
            {
                if (upDot > 0.25)
                {
                    double surf = groundSoon.Underfoot(upDir);
                    if (alt - surf > 0.05) return false;
                }
                else if (maxDistance <= 2.5f && upDot > -0.15)
                {
                    // Short horizontal wall/depenetrate probe at chest/shoulder height: check origin + endpoint clearance in O(1).
                    double surf0 = groundSoon.Underfoot(upDir);
                    if (alt - surf0 > 0.30)
                    {
                        var end = localOrigin + localDir * maxDistance;
                        double endLen = end.Length;
                        if (endLen > 1.0 && endLen - groundSoon.Radius - groundSoon.Underfoot(end / endLen) > 0.15)
                            return false;
                    }
                }
            }
        }
        var ground = groundSoon ?? Of(cp.Comp);
        if (!ground.Ray(localOrigin, localDir, maxDistance, out double distance, out var facing)) return false;
        hit = new WorldHit { Distance = (float)distance, Normal = frame.OutWay(facing.ToDouble()).ToFloat() };
        return true;
    }

    /// <summary>How high a point is over the ground of the nearest planet (m). Infinite without one.</summary>
    public double Over(in Vector3D<double> at)
    {
        if (Nearest(at, out var frame) is var planet && planet == Entity.Null) return double.PositiveInfinity;
        var ground = Of(planet.Get<PlanetComponent>());
        var from = frame.In(at);
        double far = from.Length;
        return far < 1 ? -ground.Radius : far - ground.Radius - ground.Underfoot(from / far);
    }

    /// <summary>Sparse store of felled/removed/modified foliage instances for the planet identified by <paramref name="planetSeed"/>.</summary>
    public FoliageOverrideStore FoliageOverridesOf(int planetSeed)
    {
        if (!_foliageOverrides.TryGetValue(planetSeed, out var store))
            _foliageOverrides[planetSeed] = store = new FoliageOverrideStore();
        return store;
    }

    /// <summary>
    /// Builds an immutable snapshot of all authorable <see cref="FoliageZoneComponent"/> entities and active
    /// <see cref="LevelStampStateComponent"/> clearing hulls in <paramref name="planet"/>'s local coordinate frame.
    /// </summary>
    public FoliageZoneSnapshot BuildFoliageZones(Entity planet, in PlanetFrame frame)
    {
        var planetFrame = frame;
        int planetSlot = _spaces.SlotOf(planet);
        var entries = new List<FoliageZoneSnapshot.ZoneEntry>();
        var hash = new HashCode();

        Core.World.Query(in FoliageZonesQuery, (Entity e, ref FoliageZoneComponent zone, ref TransformComponent t) =>
        {
            if (_spaces.SlotOf(e) != planetSlot) return;
            var localCenter = planetFrame.In(t.Position);
            var localRot = Quaternion.Normalize(Quaternion.Inverse(planetFrame.TurnFloat) * t.Rotation);
            var promote = zone.PromoteSpecies is { Count: > 0 } ? zone.PromoteSpecies.ToArray() : null;
            var exclude = zone.ExcludeSpecies is { Count: > 0 } ? zone.ExcludeSpecies.ToArray() : null;
            entries.Add(new FoliageZoneSnapshot.ZoneEntry(
                zone.Shape, localCenter, localRot, zone.Radius, zone.HalfExtents, zone.Falloff,
                zone.Priority, zone.DensityMultiplier, zone.ScaleMultiplier, promote,
                zone.PromotedDensityPerHectare, exclude, zone.SeedOffset, zone.TintOverride));
            hash.Add(zone.Shape);
            hash.Add((int)Math.Round(localCenter.X * 2.0));
            hash.Add((int)Math.Round(localCenter.Y * 2.0));
            hash.Add((int)Math.Round(localCenter.Z * 2.0));
            hash.Add(zone.Radius);
            hash.Add(zone.HalfExtents);
            hash.Add(zone.Falloff);
            hash.Add(zone.Priority);
            hash.Add(zone.DensityMultiplier);
            hash.Add(zone.ScaleMultiplier);
            hash.Add(zone.SeedOffset);
            if (promote != null) foreach (var s in promote) hash.Add(s);
            if (exclude != null) foreach (var s in exclude) hash.Add(s);
        });

        // Automatic oriented-box clearings around stamped maps/buildings so trees never poke through bases or runways.
        Core.World.Query(in StampsQuery, (Entity _, ref LevelStampComponent stamp, ref LevelStampStateComponent state) =>
        {
            if (!state.Loaded || state.Slot != planetSlot || stamp.Moves) return;
            var worldCenter = state.At + Vector3.Transform(state.Hull.Center, state.Turn).ToDouble();
            var localCenter = planetFrame.In(worldCenter);
            var localRot = Quaternion.Normalize(Quaternion.Inverse(planetFrame.TurnFloat) * state.Turn);
            var half = Vector3.Max(state.Hull.Half + new Vector3(4f, 12f, 4f), new Vector3(12f));
            entries.Add(new FoliageZoneSnapshot.ZoneEntry(
                FoliageZoneShape.Box, localCenter, localRot, half.Length(), half,
                falloff: 9f, priority: 1000, densityMultiplier: 0f, scaleMultiplier: 1f,
                promoteSpecies: null, promotedDensityPerHectare: 0f, excludeSpecies: null,
                seedOffset: 0, tintOverride: Vector4.Zero));
            hash.Add(state.Id);
            hash.Add((int)Math.Round(localCenter.X));
            hash.Add((int)Math.Round(localCenter.Y));
            hash.Add((int)Math.Round(localCenter.Z));
            hash.Add(half);
        });

        if (entries.Count == 0) return FoliageZoneSnapshot.Empty;
        return new FoliageZoneSnapshot(entries.ToArray(), hash.ToHashCode());
    }
}

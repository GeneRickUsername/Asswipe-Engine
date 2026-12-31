using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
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
    private readonly record struct Shape(float Radius, float Relief, float Sea, int Plates, int Cells, int Seed);

    private readonly record struct CachedPlanet(Entity Entity, PlanetComponent Comp, PlanetFrame Frame, Vector3D<double> Pos, int Slot, PlanetGround? Ground);

    [Dependency] private SpaceSystem _spaces = default!;

    private static readonly QueryDescription Planets = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();

    private readonly Dictionary<Shape, Task<PlanetGround>> _grounds = new();
    private readonly List<CachedPlanet> _cachedPlanets = new(4);
    private bool _planetsCached;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem() => Core.Ground = this;

    public override void Update(float deltaTime) => RefreshPlanets();

    private void RefreshPlanets()
    {
        _cachedPlanets.Clear();
        Core.World.Query(in Planets, (Entity e, ref PlanetComponent planet, ref TransformComponent t) =>
            _cachedPlanets.Add(new CachedPlanet(e, planet, FrameOf(t), t.Position, _spaces.SlotOf(e), Soon(planet))));
        _planetsCached = true;
    }

    /// <summary>The ground of a planet. It takes a moment the first time.</summary>
    public PlanetGround Of(in PlanetComponent planet) => Make(planet).GetAwaiter().GetResult();

    /// <summary>The same for who can wait: null while another thread still works it out.</summary>
    public PlanetGround? Soon(in PlanetComponent planet) => Make(planet) is { IsCompleted: true } made ? made.GetAwaiter().GetResult() : null;

    private Task<PlanetGround> Make(in PlanetComponent planet)
    {
        var shape = new Shape(planet.Radius, planet.MaxElevationInMeters, planet.WaterLevelRatio, planet.TectonicPointCount, planet.PlateCellCount, planet.Seed);
        if (_grounds.TryGetValue(shape, out var known)) return known;
        var rules = Proto.TryIndex<GroundRulesPrototype>(GroundRulesPrototype.DefaultId) ?? new GroundRulesPrototype();
        return _grounds[shape] = Task.Run(() => new PlanetGround(shape.Radius, shape.Relief, shape.Sea, shape.Plates, shape.Cells, shape.Seed, rules));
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
        float under = settings.WaterLevelRatio - point.Height / MathF.Max(settings.MaxElevationInMeters, 1f);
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
}

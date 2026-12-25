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

    [Dependency] private SpaceSystem _spaces = default!;

    private static readonly QueryDescription Planets = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();

    private readonly Dictionary<Shape, Task<PlanetGround>> _grounds = new();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem() => Core.Ground = this;

    public override void Update(float deltaTime) { }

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
        var (found, lies, best) = (Entity.Null, default(PlanetFrame), double.MaxValue);
        var point = at;
        int slot = _spaces.SlotAt(at);
        Core.World.Query(in Planets, (Entity e, ref PlanetComponent planet, ref TransformComponent t) =>
        {
            if (_spaces.SlotOf(e) != slot) return;
            double over = Vector3D.Distance(point, t.Position) - planet.Radius;
            if (over < best) (found, lies, best) = (e, FrameOf(t), over);
        });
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

    public bool Raycast(in Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit)
    {
        hit = default;
        if (Nearest(origin, out var frame) is var planet && planet == Entity.Null) return false;
        if (!Of(planet.Get<PlanetComponent>()).Ray(frame.In(origin), Vector3D.Normalize(frame.InWay(direction.ToDouble())), maxDistance, out double distance, out var facing)) return false;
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

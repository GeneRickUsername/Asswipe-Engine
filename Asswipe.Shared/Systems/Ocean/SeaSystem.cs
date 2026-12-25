using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Ocean;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Ocean;

/// <summary>The sea at a place.</summary>
/// <param name="Up">Away from the middle of the planet.</param>
/// <param name="Over">How high the place is over the water (m).</param>
/// <param name="Speed">How fast the water goes there (m/s).</param>
public readonly record struct SeaPoint(Entity Planet, Vector3 Up, float Over, Vector3 Speed);

/// <summary>Has the waves of every sea, and says how high the water is anywhere. It is the water that is drawn, but for the ripples.</summary>
public sealed class SeaSystem : EntitySystem
{
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    /// <summary>Farther from the still sea than this many times the usual height of its waves, there are none to look for.</summary>
    private const float Near = 2f;

    private readonly record struct Sea(Entity Planet, int Slot, PlanetFrame Frame, double Level);

    private static readonly QueryDescription Oceans = new QueryDescription().WithAll<OceanComponent, PlanetComponent, TransformComponent>();

    private readonly Dictionary<WaveSettings, WaveGrid> _waves = new();
    private readonly Dictionary<(PlanetGround, CurrentSettings), Task<CurrentMap>> _currents = new();
    private readonly List<Sea> _seas = [];
    /// <summary>In water shallower than this (m) currents get weaker, so that they take nobody off their feet at a beach.</summary>
    private const float Slack = 4f;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    /// <summary>How far the sea is from the middle of a planet (m).</summary>
    public static double Level(in PlanetComponent planet) => planet.Radius + (double)planet.WaterLevelRatio * planet.MaxElevationInMeters;

    public override void Update(float deltaTime)
    {
        _seas.Clear();
        Core.World.Query(in Oceans, (Entity e, ref OceanComponent _, ref PlanetComponent planet, ref TransformComponent transform) =>
            _seas.Add(new Sea(e, _spaces.SlotOf(e), GroundSystem.FrameOf(transform), Level(planet))));
    }

    /// <summary>There is a sea somewhere.</summary>
    public bool Any => _seas.Count > 0;

    public WaveGrid WavesOf(Entity planet)
    {
        var (ocean, settings) = (planet.Get<OceanComponent>(), planet.Get<PlanetComponent>());
        float pull = (settings.Gravity > 0f ? settings.Gravity : 1f) * TurningFrame.Gravity;
        var wanted = new WaveSettings(ocean.WindSpeed, float.DegreesToRadians(ocean.WindAngle), ocean.Fetch, pull, ocean.Seed, ocean.Tiles);
        return _waves.TryGetValue(wanted, out var known) ? known : _waves[wanted] = new WaveGrid(new WaveSpectrum(wanted));
    }

    /// <summary>The currents of a planet's sea. Null while another thread still works them out.</summary>
    public CurrentMap? CurrentsOf(Entity planet)
    {
        var (ocean, settings) = (planet.Get<OceanComponent>(), planet.Get<PlanetComponent>());
        if (ocean.CurrentSpeed <= 0f || _ground.Soon(settings) is not { } ground) return null;
        var wanted = (ground, new CurrentSettings(ocean.CurrentSpeed, ocean.CurrentEdge, ocean.Eddies, ocean.Seed));
        if (!_currents.TryGetValue(wanted, out var made))
        {
            var (level, relief) = (Level(settings) - settings.Radius, settings.MaxElevationInMeters);
            _currents[wanted] = made = Task.Run(() => new CurrentMap(ground, level, relief, wanted.Item2));
        }
        return made.IsCompleted ? made.GetAwaiter().GetResult() : null;
    }

    /// <summary>How fast the water flows there (m/s, in the world). It gets weaker the deeper the place is, and the shallower the water.</summary>
    private Vector3 Flow(in Sea sea, in Vector3D<double> up, float over, float depth)
    {
        if (CurrentsOf(sea.Planet) is not { } currents) return Vector3.Zero;
        float left = MathF.Exp(MathF.Min(over, 0f) / MathF.Max(sea.Planet.Get<OceanComponent>().CurrentDepth, 0.1f)) * Math.Clamp(depth / Slack, 0f, 1f);
        return sea.Frame.OutWay((currents.At(up) * left).ToDouble()).ToFloat();
    }

    /// <summary>The sea around a place with the ground under it, for who looks for shores. Over land there is one too. Null while it isn't worked out yet.</summary>
    public SeaShape? ShapeAt(in Vector3D<double> at)
    {
        if (_seas.Count == 0) return null;
        int slot = _spaces.SlotAt(at);
        foreach (var sea in _seas)
        {
            if (sea.Slot != slot || !Core.World.IsAlive(sea.Planet)) continue;
            double far = sea.Frame.In(at).Length;
            if (far < sea.Level * 0.5 || far > sea.Level * 2) continue;
            var settings = sea.Planet.Get<PlanetComponent>();
            if (_ground.Soon(settings) is not { } ground) return null;
            var grid = WavesOf(sea.Planet);
            grid.MoveTo(Core.NetworkMessageManager.Clock.Now.TotalSeconds);
            return new SeaShape(sea.Planet, sea.Frame, ground, grid, sea.Level, settings.Radius, sea.Planet.Get<OceanComponent>().Choppiness);
        }
        return null;
    }

    /// <summary>The sea at a place of the world. Null without one, and where the ground is over the sea, or cellars would be flooded.</summary>
    /// <param name="waves">Otherwise the sea is flat, which costs next to nothing.</param>
    public SeaPoint? At(in Vector3D<double> at, bool waves)
    {
        if (_seas.Count == 0) return null;
        int slot = _spaces.SlotAt(at);
        foreach (var sea in _seas)
        {
            if (sea.Slot != slot || !Core.World.IsAlive(sea.Planet)) continue;
            var from = sea.Frame.In(at);
            double far = from.Length;
            // Halfway to the middle is no sea of this planet any more.
            if (far < sea.Level * 0.5 || far > sea.Level * 2) continue;
            var up = from / far;
            float over = (float)(far - sea.Level);
            var facing = sea.Frame.OutWay(up).ToFloat();
            var grid = WavesOf(sea.Planet);
            bool close = MathF.Abs(over) < grid.Spectrum.SignificantHeight * Near;
            if (over > 0f && !close) return new SeaPoint(sea.Planet, facing, over, Vector3.Zero);
            var settings = sea.Planet.Get<PlanetComponent>();
            if (_ground.Soon(settings) is not { } ground) return null;
            float depth = (float)(sea.Level - settings.Radius - ground.At(up).Height);
            if (depth <= 0f) return null;
            var flow = Flow(sea, up, over, depth);
            if (!waves || !close) return new SeaPoint(sea.Planet, facing, over, flow);
            grid.MoveTo(Core.NetworkMessageManager.Clock.Now.TotalSeconds);
            float height = SeaHeight.At(grid, up, sea.Level, depth, sea.Planet.Get<OceanComponent>().Choppiness, out var speed);
            return new SeaPoint(sea.Planet, facing, over - height, sea.Frame.OutWay(speed).ToFloat() + flow);
        }
        return null;
    }
}

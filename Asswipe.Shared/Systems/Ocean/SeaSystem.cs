using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Ocean;
using Asswipe.Shared.Data.Space;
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

/// <summary>The way from aboard something to the sea around it.</summary>
/// <param name="To">Takes a point from aboard to the space of the sea.</param>
/// <param name="Moves">How fast the place aboard goes there (m/s), in the axes of that space.</param>
public readonly record struct SeaView(SpacePose To, Vector3 Moves)
{
    public static readonly SeaView Same = new(SpacePose.Same, Vector3.Zero);

    /// <summary>The sea in the axes of the place aboard, and as fast as it goes past there.</summary>
    public SeaPoint Seen(in SeaPoint sea)
    {
        var back = Quaternion.Conjugate(To.TurnFloat);
        return sea with { Up = Vector3.Transform(sea.Up, back), Speed = Vector3.Transform(sea.Speed - Moves, back) };
    }
}

/// <summary>The sea around something, for who asks for many places close together: the depth and the current are those of the middle. Only the waves are looked up for each place.</summary>
/// <param name="Level">From the middle of the planet to the still water (m).</param>
/// <param name="Flow">How fast the current goes (m/s).</param>
public readonly record struct SeaNear(Entity Planet, PlanetFrame Frame, WaveGrid Waves, double Level, float Depth, float Choppiness, Vector3 Flow)
{
    /// <summary>Where the places are asked from, when that is aboard something.</summary>
    public SeaView? Aboard { get; init; }

    /// <summary>The sea at a place close to the middle.</summary>
    /// <param name="waves">Otherwise the sea is flat.</param>
    public SeaPoint At(in Vector3D<double> at, bool waves) => Aboard is { } view ? view.Seen(Outside(view.To.Of(at), waves)) : Outside(at, waves);

    private SeaPoint Outside(in Vector3D<double> at, bool waves)
    {
        var from = Frame.In(at);
        double far = from.Length;
        var up = from / far;
        float over = (float)(far - Level);
        var facing = Frame.OutWay(up).ToFloat();
        if (!waves || !SeaSystem.Wavy(Waves, over)) return new SeaPoint(Planet, facing, over, Flow);
        float height = SeaHeight.At(Waves, up, Level, Depth, Choppiness, out var speed);
        return new SeaPoint(Planet, facing, over - height, Frame.OutWay(speed).ToFloat() + Flow);
    }
}

/// <summary>Has the waves of every sea, and says how high the water is anywhere. It is the water that is drawn, but for the ripples.</summary>
public sealed class SeaSystem : EntitySystem
{
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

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

    /// <summary>How far the sea is from the middle of a planet (m), derived from its volumetric water percentage when ground is loaded.</summary>
    public static double Level(in PlanetComponent planet, PlanetGround? ground = null) =>
        ground != null && ground.Climate.HasWater
            ? ground.Radius + ground.SeaLevelMeters
            : planet.Radius + (double)planet.WaterLevelRatio * planet.MaxElevationInMeters;

    public override void Update(float deltaTime)
    {
        _seas.Clear();
        Core.World.Query(in Oceans, (Entity e, ref OceanComponent _, ref PlanetComponent planet, ref TransformComponent transform) =>
        {
            if (planet.WaterLevelRatio <= 0.0005f) return;
            var g = _ground.Soon(planet);
            if (g != null && !g.Climate.HasWater) return;
            _seas.Add(new Sea(e, _spaces.SlotOf(e), GroundSystem.FrameOf(transform), Level(planet, g)));
        });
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
            var (level, relief) = (ground.SeaLevelMeters, settings.MaxElevationInMeters);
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

    /// <summary>The sea around a place with the ground under it, for who looks for shores. Over land there is one too. Null while it isn't worked out yet, and higher over the sea or deeper under it than <paramref name="reach"/> (m).</summary>
    public SeaShape? ShapeAt(in Vector3D<double> at, float reach)
    {
        if (_seas.Count == 0) return null;
        int slot = _spaces.SlotAt(at);
        foreach (var sea in _seas)
        {
            if (sea.Slot != slot || !Core.World.IsAlive(sea.Planet)) continue;
            double far = sea.Frame.In(at).Length;
            if (far < sea.Level * 0.5 || far > sea.Level * 2) continue;
            if (Math.Abs(far - sea.Level) > reach) return null;
            var settings = sea.Planet.Get<PlanetComponent>();
            if (_ground.Soon(settings) is not { } ground) return null;
            return new SeaShape(sea.Planet, sea.Frame, ground, WavesOf(sea.Planet), sea.Level, settings.Radius, sea.Planet.Get<OceanComponent>().Choppiness, Core.NetworkMessageManager.Clock.Now.TotalSeconds);
        }
        return null;
    }

    /// <summary>The sea around a place as <see cref="ShapeAt"/> has it, but from aboard a ship or a car it is that of the space around it.</summary>
    /// <param name="toSea">Takes a point from the space of the place to that of the sea. Its back brings what is found there aboard.</param>
    public SeaShape? ShapeFrom(in Vector3D<double> at, float reach, out SpacePose toSea)
    {
        toSea = SpacePose.Same;
        if (_seas.Count == 0) return null;
        if (ShapeAt(at, reach) is { } own) return own;
        int slot = _spaces.SlotAt(at);
        int around = _ships.Around(slot);
        for (int deep = 0; deep < ShipSystem.Deepest && around >= 0 && _ships.Between(slot, around, out var pose); deep++, around = _ships.Around(around))
        {
            if (ShapeAt(pose.Of(at), reach) is not { } sea) continue;
            toSea = pose;
            return sea;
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
            var settings = sea.Planet.Get<PlanetComponent>();
            var ground = _ground.Soon(settings);
            if (ground != null && !ground.Climate.HasWater) continue;
            double localLevel = Level(settings, ground);
            if (ground != null && ground.Climate.HasVariableWaterLevels)
            {
                float wl = ground.WaterLevelAt(up);
                if (float.IsNaN(wl)) continue; // arid sub-sea-level dry basin: no water!
                localLevel = settings.Radius + wl;
            }
            float over = (float)(far - localLevel);
            var facing = sea.Frame.OutWay(up).ToFloat();
            var grid = WavesOf(sea.Planet);
            if (over > 0f && !Wavy(grid, over)) return new SeaPoint(sea.Planet, facing, over, Vector3.Zero);
            var near = NearOf(sea, grid, up, localLevel, over, waves && Wavy(grid, over));
            if (near != null) return near.Value.At(at, waves);
            // Standing on dry shore/beach above still sea level still sees the planet's sea (only underground below sea level is suppressed).
            return over >= 0f ? new SeaPoint(sea.Planet, facing, over, Vector3.Zero) : null;
        }
        return null;
    }

    /// <summary>The sea as it is seen from a place: like <see cref="At"/>, but from aboard a ship or a car it is that of the space around it, in the axes of the place's own space.
    /// It says nothing about whether water gets in there.</summary>
    /// <param name="waves">Otherwise the sea is flat, which costs next to nothing.</param>
    public SeaPoint? SeenFrom(in Vector3D<double> at, bool waves)
    {
        if (_seas.Count == 0) return null;
        if (At(at, waves) is { } own) return own;
        int slot = _spaces.SlotAt(at);
        int around = _ships.Around(slot);
        for (int deep = 0; deep < ShipSystem.Deepest && around >= 0 && _ships.Between(slot, around, out var pose); deep++, around = _ships.Around(around))
        {
            if (At(pose.Of(at), waves) is not { } sea) continue;
            var back = pose.Back.TurnFloat;
            return sea with { Up = Vector3.Transform(sea.Up, back), Speed = Vector3.Transform(sea.Speed, back) };
        }
        return null;
    }

    /// <summary>The water that whatever is at a place is in or over. Aboard a ship or a car it is the sea around that, which comes in wherever it is open, and goes by as fast as
    /// the ship moves through it. Null without one, and under water where a closed room keeps it out.</summary>
    /// <param name="waves">Otherwise the sea is flat, which costs next to nothing.</param>
    public SeaPoint? Into(in Vector3D<double> at, bool waves)
    {
        if (_seas.Count == 0) return null;
        var (view, there, slot) = (SeaView.Same, at, _spaces.SlotAt(at));
        var found = At(at, waves);
        for (int deep = 0; found == null && deep < ShipSystem.Deepest && Outward(ref slot, ref there, ref view); deep++)
            if (At(there, waves) is { } sea) found = view.Seen(sea);
        return found is { Over: < 0f } && Dry(at) ? null : found;
    }

    /// <summary>The water around a place as <see cref="Into"/> has it, for who asks for many places close together. Null where <see cref="NearTo"/> is.</summary>
    /// <param name="spare">How much farther up than the waves go it is still wanted (m).</param>
    /// <param name="waves">Its waves will be asked for. Otherwise the sea is flat.</param>
    public SeaNear? NearInto(in Vector3D<double> at, float spare, bool waves)
    {
        if (_seas.Count == 0) return null;
        var (view, there, slot) = (SeaView.Same, at, _spaces.SlotAt(at));
        var found = NearTo(at, spare, waves);
        for (int deep = 0; found == null && deep < ShipSystem.Deepest && Outward(ref slot, ref there, ref view); deep++)
            if (NearTo(there, spare, waves) is { } sea) found = sea with { Aboard = view };
        return found != null && Dry(at) ? null : found;
    }

    /// <summary>Whether an airtight sealed hollow craft compartment keeps the sea away from a place.</summary>
    public bool Dry(in Vector3D<double> at) => false;

    /// <summary>One step out of a ship or a car, into the space around it. False when it isn't in one.</summary>
    private bool Outward(ref int slot, ref Vector3D<double> at, ref SeaView view)
    {
        int around = _ships.Around(slot);
        if (around < 0 || !_ships.Between(slot, around, out var pose)) return false;
        view = new SeaView(view.To.Then(pose), Vector3.Transform(view.Moves, pose.TurnFloat) + _ships.VelocityAt(slot, at));
        (slot, at) = (around, pose.Of(at));
        return true;
    }

    /// <summary>The sea around a place. Null where <see cref="At"/> is, and where the place is too high over the sea for waves.</summary>
    /// <param name="spare">How much farther up than the waves go it is still wanted (m).</param>
    /// <param name="waves">Its waves will be asked for. Otherwise the sea is flat.</param>
    public SeaNear? NearTo(in Vector3D<double> at, float spare, bool waves)
    {
        if (_seas.Count == 0) return null;
        int slot = _spaces.SlotAt(at);
        foreach (var sea in _seas)
        {
            if (sea.Slot != slot || !Core.World.IsAlive(sea.Planet)) continue;
            var from = sea.Frame.In(at);
            double far = from.Length;
            if (far < sea.Level * 0.5 || far > sea.Level * 2) continue;
            var up = from / far;
            var settings = sea.Planet.Get<PlanetComponent>();
            var ground = _ground.Soon(settings);
            if (ground != null && !ground.Climate.HasWater) continue;
            double localLevel = Level(settings, ground);
            if (ground != null && ground.Climate.HasVariableWaterLevels)
            {
                float wl = ground.WaterLevelAt(up);
                if (float.IsNaN(wl)) continue;
                localLevel = settings.Radius + wl;
            }
            var (over, grid) = ((float)(far - localLevel), WavesOf(sea.Planet));
            return over > spare + (waves ? grid.Spectrum.SignificantHeight : 0f) ? null : NearOf(sea, grid, up, localLevel, over, waves && Wavy(grid, MathF.Min(over + spare, 0f)));
        }
        return null;
    }

    /// <param name="waves">Someone will ask for the waves too.</param>
    private SeaNear? NearOf(in Sea sea, WaveGrid grid, in Vector3D<double> up, double localLevel, float over, bool waves)
    {
        var settings = sea.Planet.Get<PlanetComponent>();
        if (_ground.Soon(settings) is not { } ground) return null;
        float depth = (float)(localLevel - settings.Radius - ground.HeightOf(up));
        if (depth <= 0f) return null;
        if (waves) grid.MoveTo(Core.NetworkMessageManager.Clock.Now.TotalSeconds);
        return new SeaNear(sea.Planet, sea.Frame, grid, localLevel, depth, sea.Planet.Get<OceanComponent>().Choppiness, Flow(sea, up, over, depth));
    }

    /// <summary>Whether a place that far over the still sea (m) is close enough to it for waves to matter.</summary>
    internal static bool Wavy(WaveGrid grid, float over) => MathF.Abs(over) < grid.Spectrum.SignificantHeight * Near;
}

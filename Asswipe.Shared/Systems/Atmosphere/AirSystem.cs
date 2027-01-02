using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Spills;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;
using Arch.Core.Extensions;

namespace Asswipe.Shared.Systems.Atmosphere;

/// <summary>
/// "What is the air here?" A room of blocks answers first, then the nearest planet, then, aboard a ship or station, whatever it flies through, and then the map
/// (<see cref="MapInfoComponent.AirPressure"/>). Rooms are only known to whoever runs the world, so a client that is
/// connected asks this for the outdoors only; the server tells it what its own character breathes.
/// </summary>
public sealed class AirSystem : EntitySystem
{
    private static readonly QueryDescription Planets = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();


    /// <summary>kPa that the liquid itself presses with, at least.</summary>
    private const float Under = 7f;
    private static readonly Dictionary<string, float> Sea = new() { [FluidContainersComponent.Water] = 1f };

    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpillSystem _spills = default!;
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private GroundSystem _ground = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void Update(float deltaTime) { }

    /// <summary>The planet nearest to a point in the same space, by distance to its sea level; <see cref="Entity.Null"/> without one.</summary>
    public Entity NearestPlanet(Vector3D<double> point, out Vector3D<double> centre, int? inSlot = null)
    {
        Entity nearest = Entity.Null;
        Vector3D<double> nearestCentre = default;
        double best = double.MaxValue;
        int slot = inSlot ?? _spaces.SlotAt(point);
        Core.World.Query(in Planets, (Entity e, ref PlanetComponent planet, ref TransformComponent transform) =>
        {
            if (_spaces.SlotOf(e) != slot) return;
            Vector3D<double> at = transform.WorldMatrix.GetTranslation().LengthSquared > 1e-6 ? transform.WorldMatrix.GetTranslation() : transform.Position;
            double height = Vector3D.Distance(point, at) - AirModel.SeaRadius(planet);
            if (height >= best) return;
            best = height;
            nearest = e;
            nearestCentre = at;
        });
        centre = nearestCentre;
        return nearest;
    }

    public Air AirAt(Vector3D<double> point, bool waves = true)
    {
        // A head under water breathes water. The air over it presses on it.
        if (_spills.Over(point) is { } liquid)
        {
            Air over = AirAround(point);
            return Air.Of(MathF.Max(over.Pressure, Under), (float)liquid.Holds.Temperature, liquid.Holds.Litres.ToDictionary(l => l.Key, l => (float)l.Value));
        }
        if (_sea.Any && _sea.Into(point, waves) is { Over: < 0f })
        {
            Air over = AirAround(point);
            return Air.Of(MathF.Max(over.Pressure, Under), over.Temperature, Sea);
        }
        return AirAround(point);
    }

    private Air AirAround(Vector3D<double> point, int depth = 0) =>
        depth >= 8 ? Breathable(0f) : Outdoors(point, depth + 1);

    /// <summary>The air at a point as if no room of its own space were there.</summary>
    public Air Outdoors(Vector3D<double> point) => Outdoors(point, 0);

    private Air Outdoors(Vector3D<double> point, int depth)
    {
        if (depth >= 8) return Breathable(0f);
        // The throat of a wormhole has the air of the mouth that is nearer.
        if (_spaces.EntityOf(_spaces.SlotAt(point)) is var space && space != Entity.Null && space.Has<WormholeThroatComponent>())
        {
            var throat = space.Get<WormholeThroatComponent>();
            return AirAround(point.Z >= space.Get<TransformComponent>().Position.Z ? throat.Front : throat.Back, depth + 1);
        }
        Entity planet = NearestPlanet(point, out var centre);
        if (planet != Entity.Null && Core.World.Has<AtmosphereComponent>(planet))
        {
            var pComp = Core.World.Get<PlanetComponent>(planet);
            var pFrame = GroundSystem.FrameOf(Core.World.Get<TransformComponent>(planet));
            Air outdoors = AirModel.At(pComp, Core.World.Get<AtmosphereComponent>(planet), _ground.Soon(pComp), pFrame, point);
            if (!outdoors.IsVacuum) return outdoors;
        }
        // Whatever isn't shut in aboard is open to what the ship flies through.
        int slot = _spaces.SlotAt(point), around = _ships.Around(slot);
        if (planet != Entity.Null || around < 0 || !_ships.Between(slot, around, out var pose)) return Breathable(_spaces.InfoAt(point).AirPressure);
        var there = pose.Of(point);
        if (_spaces.SlotAt(there) == around) return AirAround(there, depth + 1);
        // So far out no planet has air any more.
        return Breathable(_spaces.EntityOf(around) is var outer && outer != Entity.Null && outer.Has<MapInfoComponent>() ? outer.Get<MapInfoComponent>().AirPressure : 0f);
    }

    private static readonly Dictionary<string, float> DefaultBreathable = new() { ["Nitrogen"] = 0.78f, ["Oxygen"] = 0.21f };

    /// <summary>Standard breathable air at a given pressure (kPa).</summary>
    public Air Breathable(float pressure) => Air.Of(pressure, 20f, DefaultBreathable);
}

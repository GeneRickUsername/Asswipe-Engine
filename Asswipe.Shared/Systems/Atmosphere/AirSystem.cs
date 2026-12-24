using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Spills;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;
using Arch.Core.Extensions;

namespace Asswipe.Shared.Systems.Atmosphere;

/// <summary>
/// "What is the air here?" A room of blocks answers first, then the nearest planet, then the map
/// (<see cref="MapInfoComponent.AirPressure"/>). Rooms are only known to whoever runs the world, so a client that is
/// connected asks this for the outdoors only; the server tells it what its own character breathes.
/// </summary>
public sealed class AirSystem : EntitySystem
{
    private static readonly QueryDescription Planets = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();


    /// <summary>kPa that the liquid itself presses with, at least.</summary>
    private const float Under = 7f;

    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private RoomAirSystem _rooms = default!;
    [Dependency] private SpillSystem _spills = default!;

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

    public Air AirAt(Vector3D<double> point)
    {
        // A head under water breathes water. The air over it presses on it.
        if (_spills.Over(point) is { } liquid)
        {
            Air over = AirAround(point);
            return Air.Of(MathF.Max(over.Pressure, Under), (float)liquid.Holds.Temperature, liquid.Holds.Litres.ToDictionary(l => l.Key, l => (float)l.Value));
        }
        return AirAround(point);
    }

    private Air AirAround(Vector3D<double> point)
    {
        if (_rooms.ZoneAt(point) is { } zone) return _rooms.AirIn(zone);
        // The throat of a wormhole has the air of the mouth that is nearer.
        if (_spaces.EntityOf(_spaces.SlotAt(point)) is var space && space != Entity.Null && space.Has<WormholeThroatComponent>())
        {
            var throat = space.Get<WormholeThroatComponent>();
            return AirAround(point.Z >= space.Get<TransformComponent>().Position.Z ? throat.Front : throat.Back);
        }
        Entity planet = NearestPlanet(point, out var centre);
        if (planet != Entity.Null && Core.World.Has<AtmosphereComponent>(planet))
        {
            Air outdoors = AirModel.At(Core.World.Get<PlanetComponent>(planet), Core.World.Get<AtmosphereComponent>(planet), centre, point);
            if (!outdoors.IsVacuum) return outdoors;
        }
        return Breathable(_spaces.InfoAt(point).AirPressure);
    }

    /// <summary>The air rooms start with, at a pressure (kPa).</summary>
    public Air Breathable(float pressure) => Air.Of(pressure, _rooms.Settings.Temperature, _rooms.Settings.Breathable);
}

using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Shared.Atmosphere;

/// <summary>
/// "What is the air here?" Server and client answer from the same components, so nothing extra is sent. Outdoors the
/// nearest planet answers; with none, or none with air, it is vacuum. (Sealed rooms and suits will answer first once
/// they exist.)
/// </summary>
public sealed class AirSystem : EntitySystem
{
    private static readonly QueryDescription Planets = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void Update(float deltaTime) { }

    /// <summary>The planet nearest to a point, by distance to its sea level; <see cref="Entity.Null"/> without one.</summary>
    public Entity NearestPlanet(Vector3D<double> point, out Vector3D<double> centre)
    {
        Entity nearest = Entity.Null;
        Vector3D<double> nearestCentre = default;
        double best = double.MaxValue;
        Core.World.Query(in Planets, (Entity e, ref PlanetComponent planet, ref TransformComponent transform) =>
        {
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
        Entity planet = NearestPlanet(point, out var centre);
        if (planet == Entity.Null || !Core.World.Has<AtmosphereComponent>(planet)) return Air.Vacuum;
        return AirModel.At(Core.World.Get<PlanetComponent>(planet), Core.World.Get<AtmosphereComponent>(planet), centre, point);
    }
}

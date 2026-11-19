using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;

namespace Asswipe.Systems.Physics;

public sealed class PlanetGravitySystem : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;

    private readonly List<PlanetGravityData> _planetCache = new();

    // Arch: Declarative query description for planet entities
    private readonly QueryDescription _planetQueryDesc = new QueryDescription()
        .WithAll<PlanetComponent, TransformComponent>();

    // Route execution to the Main or PrePhysics phase in your SystemRegistry schedule
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        // Obtain typed ref directly from your custom wrapper
        ref var callbacks = ref _physics.GravityCallbacks;

        _planetCache.Clear();

        // 1. Gather all active planet centers and gravity parameters using Arch query
        Core.World.Query(in _planetQueryDesc, (ref PlanetComponent planet, ref TransformComponent transform) =>
        {
            _planetCache.Add(new PlanetGravityData
            {
                Center = transform.Position.ToFloat(),
                GravitationalParameter = 9.81f, // Surface gravity acceleration (m/s^2)
                MaxRadius = planet.Radius * 3f   // Cutoff sphere of influence
            });
        });

        // 2. Resize array buffer if needed
        if (callbacks.Planets == null || callbacks.Planets.Length < _planetCache.Count)
        {
            callbacks.Planets = new PlanetGravityData[_planetCache.Count];
        }

        // 3. Update callback state directly via reference
        _planetCache.CopyTo(callbacks.Planets);
        callbacks.ActivePlanetCount = _planetCache.Count;
    }
}
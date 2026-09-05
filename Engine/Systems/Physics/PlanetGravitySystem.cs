using System;
using System.Collections.Generic;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Physics;
using BepuPhysics;

namespace Asswipe.Engine.Systems.Physics;

public sealed class PlanetGravitySystem : EntitySystem
{
    private readonly List<PlanetGravityData> _planetCache = new();

    public override void RegisterSystem(World world)
    {
        world.System<TransformComponent, PlanetComponent>("PlanetGravitySystem")
            .Kind(Ecs.OnUpdate)
            .Iter((Iter it, Span<TransformComponent> transforms, Span<PlanetComponent> planets) =>
            {
                if (!world.Has<PhysicsContextComponent>()) return;

                ref var physCtx = ref world.GetMut<PhysicsContextComponent>();
                var physicsContext = physCtx.PhysicsContext;

                // Option A: Obtain typed ref directly from your custom wrapper
                ref var callbacks = ref physicsContext.GravityCallbacks;

                _planetCache.Clear();

                // 1. Gather all active planet centers and gravity parameters
                for (int i = 0; i < it.Count(); i++)
                {
                    var transform = transforms[i];
                    var planet = planets[i];

                    _planetCache.Add(new PlanetGravityData
                    {
                        Center = transform.Position,
                        GravitationalParameter = 9.81f, // Surface gravity acceleration (m/s^2)
                        MaxRadius = planet.Radius * 3f   // Cutoff sphere of influence
                    });
                }

                // 2. Resize array buffer if needed
                if (callbacks.Planets == null || callbacks.Planets.Length < _planetCache.Count)
                {
                    callbacks.Planets = new PlanetGravityData[_planetCache.Count];
                }

                // 3. Update callback state directly via reference
                _planetCache.CopyTo(callbacks.Planets);
                callbacks.ActivePlanetCount = _planetCache.Count;
            });
    }
}
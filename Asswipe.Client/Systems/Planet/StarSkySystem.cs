using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;

namespace Asswipe.Client.Systems.Planet;

/// <summary>
/// Keeps the stars there from the start on, whatever map there is or none. They go with everything else when a map does, and come
/// back right after.
/// </summary>
public sealed class StarSkySystem : EntitySystem
{
    [Dependency] private CameraSystem _camera = default!;

    private const string Prototype = "StarSky";

    private Entity _sky = Entity.Null;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>What the stars look like, and how they are turned. Null while there are none.</summary>
    public (StarSkyComponent Look, Quaternion Turned)? Sky =>
        _sky != Entity.Null && _sky.IsAlive() ? (_sky.Get<StarSkyComponent>(), _sky.Get<TransformComponent>().Rotation) : null;

    public override void Update(float deltaTime)
    {
        if (Sky is null) Place();
    }

    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev)
    {
        if (Sky is not null) DespawnEntity(_sky);
        Place();
    }

    private void Place()
    {
        _sky = Proto.SpawnFromPrototype(Prototype);
        if (_sky == Entity.Null) return;
        ref var transform = ref _sky.Get<TransformComponent>();
        transform.WorldMatrix = transform.LocalMatrix;
        _camera.Rest(_sky);
    }
}

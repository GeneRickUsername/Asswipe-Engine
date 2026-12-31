using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Gravity;

namespace Asswipe.Systems.Physics;

/// <summary>Has the physics engine pull loose things and ragdolls the way <see cref="GravitySystem"/> says.</summary>
public sealed class PlanetGravitySystem : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private GravitySystem _gravity = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void Update(float deltaTime) => _physics.GravityCallbacks.Field = _gravity.Field;
}

using System.Numerics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Systems.Physics;

/// <summary>Before each physics step the air that an open ship or car moves through pushes the loose things and limp bodies aboard (<see cref="AirstreamSystem"/>).</summary>
public sealed class AirstreamDragSystem : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private AirstreamSystem _stream = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem() => _physics.Stepping += Step;

    public override void Update(float deltaTime) { }

    private void Step(float dt)
    {
        if (!_spaces.Map.Several) return;
        var bodies = _physics.Simulation.Bodies;
        ref var active = ref bodies.ActiveSet;
        for (int i = 0; i < active.Count; i++)
        {
            var handle = active.IndexToHandle[i];
            var body = bodies[handle];
            if (body.Kinematic || _physics.CollisionGroups.IsProxy(handle)) continue;
            Vector3 push = _stream.PushAt(_physics.Places.Out(body.Pose.Position), body.Velocity.Linear);
            if (push != Vector3.Zero) body.Velocity.Linear += push * dt;
        }
    }
}

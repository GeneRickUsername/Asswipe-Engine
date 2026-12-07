using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Movement;

/// <summary>
/// Other players' characters are not simulated here (CombatMovementSystem skips replicated, non-predicted characters):
/// their transform and movement state come from the server. This feeds the replicated velocity into the procedural gait so
/// their legs still walk and run.
/// </summary>
public sealed class RemoteCharacterSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 10; // after ClientPacketConsumerSystem applied this frame's state

    private static readonly QueryDescription Remote = new QueryDescription()
        .WithAll<ReplicatedTag, CombatMovementComponent, ProceduralLocomotionComponent, TransformComponent>()
        .WithNone<PredictedLocallyComponent>();

    public override void Update(float deltaTime)
    {
        Core.World.Query(in Remote, (ref CombatMovementComponent move, ref ProceduralLocomotionComponent loco, ref TransformComponent t) =>
        {
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            Vector3 hVel = move.Velocity - up * Vector3.Dot(move.Velocity, up);
            float speed = hVel.Length();
            loco.MoveSpeed = move.Grounded ? speed : 0f;
            if (speed > 0.05f) loco.MoveDirection = hVel / speed;
        });
    }
}

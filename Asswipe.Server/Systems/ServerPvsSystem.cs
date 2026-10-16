using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Server.Network;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Components.Network;
using Asswipe.Shared.Pipelines;

namespace Asswipe.Server.Systems;

public sealed class ServerPvsSystem : EntitySystem
{
    private Query<TransformComponent, NetworkIdComponent, ReplicatedTag> _replicatedQuery = default!;
    private const float PvsViewRadius = 5000.0f; // 5km visibility radius

    public override void RegisterSystem()
    {
        _replicatedQuery = World.Query<TransformComponent, NetworkIdComponent, ReplicatedTag>();

        World.System("ServerPvsSystem")
            .Kind<PrePhysicsPipeline>()
            .Run((Iter it) =>
            {
                // Iterate over all connected client sessions (pseudo-code collection)
                foreach (var session in ServerNetworkManager.ActiveSessions)
                {
                    if (!session.CameraEntity.IsAlive()) continue;
                    ref var camTransform = ref session.CameraEntity.Get<TransformComponent>();
                    Vector3 camPos = camTransform.Position.ToFloat();

                    session.VisibleEntities.Clear();

                    // Evaluate PVS for all replicated entities
                    _replicatedQuery.Each((Entity e, ref TransformComponent transform, ref NetworkIdComponent netId, ref ReplicatedTag tag) =>
                    {
                        Vector3 entPos = transform.Position.ToFloat();
                        float distanceSquared = Vector3.DistanceSquared(camPos, entPos);

                        // If entity is within the client's PVS radius, mark it as visible
                        if (distanceSquared <= (PvsViewRadius * PvsViewRadius))
                        {
                            session.VisibleEntities.Add(netId.NetId);
                        }
                    });

                    // Now session.VisibleEntities contains exactly what this client should receive in this tick's state packet!
                }
            });
    }
}

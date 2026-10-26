using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Components.Network;
using Asswipe.Shared.Engine.Visualizer;
using Asswipe.Shared.Pipelines;

namespace Asswipe.Client.Systems;

public sealed partial class ClientEntityInspectorSystem : EntitySystem
{
    private Query<NetworkIdComponent> _inspectorQuery = default!;

    public override void RegisterSystem()
    {
        // Only target entities synced over the network
        _inspectorQuery = World.QueryBuilder<NetworkIdComponent>().Build();

        World.System("ClientEntityInspectorSystem")
            .Kind<PostPhysicsPipeline>()
            .Run((Iter it) =>
            {
                var inspectorList = new List<ClientEntityInspectorItem>();

                _inspectorQuery.Each((Entity e, ref NetworkIdComponent netId) =>
                {
                    ulong entityId = e.Id;
                    var entityItem = new ClientEntityInspectorItem
                    {
                        EntityId = entityId,
                        DisplayName = $"Replicated Entity #{entityId} [NetId: {netId.NetId.Id}]"
                    };

                    inspectorList.Add(entityItem);
                });

                EngineMetrics.SetInspectorEntities(inspectorList);
            });
    }
}
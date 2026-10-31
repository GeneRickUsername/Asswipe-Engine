using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Visualizer;
using Asswipe.Shared.Network;
using Asswipe.Shared.Pipelines;

namespace Asswipe.Client.Systems;

public sealed partial class ClientEntityInspectorSystem : EntitySystem
{
    private Query<NetworkIdComponent> _inspectorQuery = default!;

    public override void RegisterSystem()
    {
        _inspectorQuery = World.QueryBuilder<NetworkIdComponent>().Build();

        World.System("ClientEntityInspectorSystem")
            .Kind<PostPhysicsPipeline>()
            .Run((Iter it) =>
            {
                var inspectorList = new List<ClientEntityInspectorItem>();
                ulong selectedId = EngineMetrics.RequestedInspectorEntityId;

                _inspectorQuery.Each((e, ref net) =>
                {
                    ulong entityId = e.Id;
                    var entityItem = new ClientEntityInspectorItem
                    {
                        EntityId = entityId,
                        DisplayName = $"Replicated Entity #{entityId} [NetId: {net.NetId.Id}]"
                    };

                    // PERFORMANCE OPTIMIZATION: Only run heavy reflection if this entity is selected!
                    if (entityId == selectedId)
                    {
                        var components = EntityComponentHelper.InspectComponents(e);
                        foreach (var comp in components)
                        {
                            entityItem.Components.Add(comp);
                        }
                    }

                    inspectorList.Add(entityItem);
                });

                EngineMetrics.SetInspectorEntities(inspectorList);
            });
    }
}
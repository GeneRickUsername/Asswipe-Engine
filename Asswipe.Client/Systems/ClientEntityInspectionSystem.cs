using System.Collections.Generic;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Components.Network;
using Asswipe.Shared.Engine.Visualizer;
using Asswipe.Shared.Network;
using Asswipe.Shared.Pipelines;
using Flecs.NET.Core;

namespace Asswipe.Client.Systems;

public sealed partial class ClientEntityInspectorSystem : EntitySystem
{
    private Query _inspectorQuery = default!;

    public override void RegisterSystem()
    {
        _inspectorQuery = World.QueryBuilder().With(Ecs.Prefab).Not().With(Ecs.Pipeline).Not().With(Ecs.Module).Not().With(Ecs.System).Not().Build();

        World.System("ClientEntityInspectorSystem")
            .Kind<PostPhysicsPipeline>()
            .Run((Iter it) =>
            {
                var inspectorList = new List<ClientEntityInspectorItem>();
                ulong selectedId = EngineMetrics.RequestedInspectorEntityId;

                _inspectorQuery.Each((Entity e) =>
                {
                    ulong entityId = e.Id;
                    var entityItem = new ClientEntityInspectorItem
                    {
                        EntityId = entityId,
                        DisplayName = $"Client Entity #{entityId}"
                    };

                    if (e.Has<NetworkIdComponent>() && e.Get<NetworkIdComponent>() is { } netId)
                    {
                        entityItem.DisplayName = $"Replicated Entity #{entityId} [NetId: {netId.NetId.Id}]";
                    }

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
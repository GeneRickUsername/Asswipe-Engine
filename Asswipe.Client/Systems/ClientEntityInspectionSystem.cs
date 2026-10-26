using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Debug;
using Asswipe.Shared.Pipelines;

namespace Asswipe.Client.Systems;

public sealed class ClientEntityInspectorSystem : EntitySystem
{
    public override void RegisterSystem()
    {
        World.System("ClientEntityInspectorSystem")
            .Kind<PostPhysicsPipeline>()
            .Run((Iter it) =>
            {
                var inspectorList = new List<ClientEntityInspectorItem>();

                // Safely iterate the client Flecs world on the engine thread
                World.Each((ref Entity e) =>
                {
                    ulong entityId = e.Id;
                    var entityItem = new ClientEntityInspectorItem
                    {
                        EntityId = entityId,
                        DisplayName = $"Entity #{entityId}"
                    };

                    // Optional: Inspect components/fields here if desired

                    inspectorList.Add(entityItem);
                });

                // Push thread-safely into the metrics bridge
                EngineMetrics.SetInspectorEntities(inspectorList);
                //LogInfo($"Count: {inspectorList.Count}");
            });
    }
}
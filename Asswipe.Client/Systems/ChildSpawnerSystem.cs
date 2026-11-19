using Arch.Core.Extensions;
using Asswipe.Client.Systems;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;

namespace Asswipe.Systems;

public sealed partial class ChildSpawnerSystem : EntitySystem
{
    [Dependency] private EntityHierarchySystem _hierarchy = default!;

    // Arch: Define a declarative QueryDescription for entities with a ChildSpawnerComponent
    private readonly QueryDescription _spawnerQueryDesc = new QueryDescription()
        .WithAll<ChildSpawnerComponent>();

    // Route execution to your standard Main phase in SystemRegistry
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        // Arch query execution over all entities with ChildSpawnerComponent
        Core.World.Query(in _spawnerQueryDesc, (Entity parentEntity, ref ChildSpawnerComponent spawner) =>
        {
            foreach (var childData in spawner.Children)
            {
                if (string.IsNullOrEmpty(childData.Id))
                    continue;

                var proto = Proto.Index(childData);

                // Spawn entity using your updated PrototypeManager
                Entity childEntity = Proto.SpawnFromPrototype(proto.PrototypeId);

                // Arch uses default(Entity) to represent an invalid/null entity handle
                if (childEntity == default)
                {
                    LogError($"Failed to spawn '{childData.Id}'.");
                    continue;
                }

                // Apply initial transform component
                var transform = new TransformComponent
                {
                    Position = proto.LocalPosition.ToDouble(),
                    Rotation = proto.LocalRotation,
                    Scale = proto.LocalScale
                };

                // Add or set the transform component on the newly spawned entity in Arch
                if (childEntity.Has<TransformComponent>())
                {
                    SetComponent(childEntity, transform);
                }
                else
                {
                    AddComponent(childEntity, transform);
                }

                // Handle Parent-Child relationship in Arch (via custom ParentComponent)
                _hierarchy.AttachChild(parentEntity, childEntity);
                LogInfo($"Spawned child '{proto.PrototypeId}' as entity #{childEntity.Id} for parent #{parentEntity.Id}.");
            }

            // Remove the spawner component so it triggers only once (one-shot spawner)
            RemoveComponent<ChildSpawnerComponent>(parentEntity);
        });
    }
}
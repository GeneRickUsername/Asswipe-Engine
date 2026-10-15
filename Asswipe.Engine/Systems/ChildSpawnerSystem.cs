using Asswipe.Engine.Components;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Prototypes;

namespace Asswipe.Engine.Systems;

public sealed partial class ChildSpawnerSystem : EntitySystem
{
    public override void RegisterSystem()
    {
        World.System<ChildSpawnerComponent>("ChildSpawnerSystem")
            .Each((Entity parentEntity, ref ChildSpawnerComponent spawner) =>
            {
                foreach (var childData in spawner.Children)
                {
                    if (string.IsNullOrEmpty(childData.Id))
                        continue;

                    var proto = Proto.Index<ChildPrototype>(childData.Id);
                    Entity childEntity = Proto.SpawnFromPrototype(proto.PrototypeId);


                    if (!childEntity.IsAlive())
                    {
                        LogError($"Failed to spawn '{childData.Id}'.");
                        continue;
                    }


                    childEntity.Set(new TransformComponent
                    {
                        Position = proto.LocalPosition.ToDouble(),
                        Rotation = proto.LocalRotation,
                        Scale = proto.LocalScale
                    });

                    childEntity.ChildOf(parentEntity);

                    LogInfo($"Spawned child '{proto.PrototypeId}' as entity '{childEntity}' for parent '{parentEntity}'.");
                }

                parentEntity.Remove<ChildSpawnerComponent>();
            });
    }
}
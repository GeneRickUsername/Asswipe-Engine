using Asswipe.Engine.Components;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Prototypes;

namespace Asswipe.Engine.Systems;

public sealed partial class ChildSpawnerSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        // Fetch instance from World context
        var prototypeManager = core.PrototypeManager;

        world.System<ChildSpawnerComponent>("ChildSpawnerSystem")
            .Each((Entity parentEntity, ref ChildSpawnerComponent spawner) =>
            {
                foreach (var childData in spawner.Children)
                {
                    if (string.IsNullOrEmpty(childData.Id))
                        continue;

                    var proto = prototypeManager.Index<ChildPrototype>(childData.Id);
                    Entity childEntity = prototypeManager.SpawnFromPrototype(proto.PrototypeId);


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
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Managers;

namespace Asswipe.Engine.Systems.MeshSetup;

public sealed partial class MaterialLoadSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        var materialManager = engine.MaterialManager;

        world.Observer<MaterialComponent>("OnMaterialAddedOrChanged")
            .Event(Ecs.OnSet)
            .Each((entity, ref matComp) =>
            {
                if (string.IsNullOrEmpty(matComp.AlbedoPath))
                {
                    LogError($"Material AlbedoPath is empty for entity {entity.Id}");
                    return;
                }

                MaterialKey key = new(matComp.AlbedoPath, matComp.NormalPath ?? string.Empty);
                uint loadedId = materialManager.GetOrLoad(key);

                if (matComp.MaterialId != loadedId)
                {
                    ref var mutMat = ref entity.GetMut<MaterialComponent>();
                    mutMat.MaterialId = loadedId;
                }

                LogInfo($"Loaded Material ID {loadedId} for entity {entity.Id}");
            });
    }
}
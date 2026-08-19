using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Graphics;

namespace Asswipe.Engine.Systems;

public sealed partial class MeshLoadSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        var meshManager = world.Get<EngineContext>().MeshManager;

        // Observer triggers whenever MeshComponent is set on an entity
        world.Observer<MeshComponent>("OnMeshAddedOrChanged")
            .Event(Ecs.OnSet)
            .Each((Entity entity, ref MeshComponent meshComp) =>
            {
                // If MeshId is already loaded and path hasn't changed, skip
                if (string.IsNullOrEmpty(meshComp.MeshPath))
                {
                    LogError($"Mesh path is empty for entity {entity.Id}");
                    return;
                }

                // Load or fetch cached Mesh ID from GPU Mesh Manager
                uint loadedId = meshManager.GetOrLoadMesh(meshComp.MeshPath);

                // If the Mesh ID changed, update memory directly via GetMut 
                // (Using GetMut prevents triggering OnSet recursively)
                if (meshComp.MeshId != loadedId)
                {
                    ref var mutMesh = ref entity.GetMut<MeshComponent>();
                    mutMesh.MeshId = loadedId;
                }
                LogInfo($"Loaded Mesh ID {loadedId} for entity {entity.Id}");
            });
    }
}
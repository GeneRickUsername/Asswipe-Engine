using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Mesh;

namespace Asswipe.Engine.Systems.MeshSetup;

public sealed partial class MeshLoadSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        var meshManager = world.Get<EngineContext>().MeshManager;

        // Observer triggers whenever MeshComponent is set on an entity
        world.Observer<LoadMeshComponent>("OnMeshAddedOrChanged")
            .Event(Ecs.OnSet)
            .Each((entity, ref meshComp) =>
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
                ref var mesh = ref entity.GetMut<RenderMeshComponent>();

                if (!entity.Has<RenderMeshComponent>())
                {
                    entity.Set(new RenderMeshComponent { MeshId = loadedId} );
                }
                else
                {
                    if (mesh.MeshId != loadedId)
                    {
                        meshManager.UnloadMesh(mesh.MeshId);
                        mesh.MeshId = loadedId;
                    }
                }

                LogInfo($"Loaded Mesh ID {loadedId} for entity {entity.Id}");
            });
    }
}
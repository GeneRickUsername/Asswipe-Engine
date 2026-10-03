using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Mesh;

namespace Asswipe.Engine.Systems;

public sealed partial class VulkanRenderObserver : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        var meshManager = engine.MeshManager;

        world.Observer<RenderMeshComponent>("OnMeshDeleted")
            .Event(Ecs.OnRemove)
            .Each((Entity entity, ref RenderMeshComponent mesh) =>
            {
                meshManager.UnloadMesh(mesh.MeshId);
            });
    }
}
using Asswipe.Client.Managers;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems;

public sealed partial class VulkanRenderObserver : EntitySystem
{
    [Dependency] private VulkanMeshManager _mesh = default!;

    public override void RegisterSystem()
    {
        World.Observer<RenderMeshComponent>("OnMeshDeleted")
            .Event(Ecs.OnRemove)
            .Each((Entity entity, ref RenderMeshComponent mesh) =>
            {
                _mesh.UnloadMesh(mesh.MeshId);
            });
    }
}

using Asswipe.Client.Managers;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems;

public sealed partial class VulkanRenderObserver : EntitySystem
{
    [Dependency] private VulkanMeshManager _mesh = default!;

    public override void RegisterSystem()
    {

    }

    /// <summary>
    /// Safely unloads and cleans up GPU mesh resources when an entity with a RenderMeshComponent is destroyed.
    /// Call this prior to calling world.Destroy(entity) or when removing the RenderMeshComponent.
    /// </summary>
    public void CleanupMesh(World world, Entity entity)
    {
        if (entity == default || !world.IsAlive(entity)) return;

        if (world.Has<RenderMeshComponent>(entity))
        {
            ref var mesh = ref world.Get<RenderMeshComponent>(entity);
            if (mesh.MeshId != 0)
            {
                _mesh.UnloadMesh(mesh.MeshId);
                mesh.MeshId = 0;
            }

            RemoveComponent<RenderMeshComponent>(entity);
            LogInfo($"Unloaded GPU mesh for entity #{entity.Id}");
        }
    }

    /// <summary>
    /// Full entity despawn helper that ensures all GPU buffers and unmanaged resources 
    /// attached to the entity are released before destroying the entity in Arch.
    /// </summary>
    public void DespawnEntityWithResources(World world, Entity entity)
    {
        if (entity == default || !world.IsAlive(entity)) return;

        // Clean up render meshes
        CleanupMesh(world, entity);

        // Add additional unmanaged resource cleanups here if needed (e.g., textures, audio handles)

        // Finally, destroy the entity handle in Arch
        world.Destroy(entity);
    }

    public override void Update(float deltaTime) { }
}
using System.Numerics;
using Asswipe.Engine.Components.Bones;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Silk.NET.Assimp;

namespace Asswipe.Engine.Systems.MeshSetup;

public sealed partial class MeshLoadSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        var meshManager = engine.MeshManager;

        world.Observer<LoadMeshComponent>("OnMeshAddedOrChanged")
            .Event(Ecs.OnSet)
            .Each((Entity entity, ref LoadMeshComponent meshComp) =>
            {
                if (string.IsNullOrEmpty(meshComp.MeshPath))
                {
                    LogError($"Mesh path is empty for entity {entity.Id}");
                    return;
                }

                uint loadedId = meshManager.GetOrLoadMesh(meshComp.MeshPath);

                bool isMeshChanged = false;

                if (!entity.Has<RenderMeshComponent>())
                {
                    entity.Set(new RenderMeshComponent { MeshId = loadedId });
                    isMeshChanged = true;
                }
                else
                {
                    ref var mesh = ref entity.GetMut<RenderMeshComponent>();
                    if (mesh.MeshId != loadedId)
                    {
                        meshManager.UnloadMesh(mesh.MeshId);
                        mesh.MeshId = loadedId;
                        isMeshChanged = true;
                    }
                }

                // If mesh changed, clean up old skeleton and rebuild
                if (isMeshChanged)
                {
                    ClearSkeletonHierarchy(entity);
                    RebuildSkeletonHierarchy(world, meshManager, entity, loadedId);
                }

                LogInfo($"Loaded Mesh ID {loadedId} for entity {entity.Id}");
            });
    }

    /// <summary>
    /// Destroys all Flecs child entities (bones) attached to this entity and removes SkeletonComponent.
    /// </summary>
    private static void ClearSkeletonHierarchy(Entity entity)
    {
        if (entity.Has<SkeletonComponent>())
        {
            entity.Remove<SkeletonComponent>();
        }

        // Native Flecs API: Iterates over all entities having (Ecs.ChildOf, entity) and destructs them
        entity.Children(child =>
        {
            child.Destruct();
        });
    }

    private static void RebuildSkeletonHierarchy(World world, VulkanMeshManager meshManager, Entity entity, uint meshId)
    {
        VulkanMeshAsset? meshAsset = meshManager.GetMesh(meshId);
        if (meshAsset?.SkeletonData == null) return;

        SkeletonComponent? skeleton = SkeletonExtensions.SpawnSkeletonHierarchy(world, meshAsset.SkeletonData, entity);
        if (skeleton.HasValue)
        {
            entity.Set(skeleton.Value);

            // Ensure SkinnedMeshComponent exists and has allocated matrix buffers
            entity.Set(new SkinnedMeshComponent
            {
                BoneTexelOffset = 0,
                FinalBoneMatrices = new Matrix4x4[meshAsset.SkeletonData.BoneCount]
            });
        }
    }
}
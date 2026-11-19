using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.MeshSetup;

public sealed partial class MeshLoadSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _mesh = default!;
    [Dependency] private EntityHierarchySystem _hierarchy = default!; // Injected for parent/child mapping

    // Arch: Declarative query to scan entities requesting mesh loading/updates
    private readonly QueryDescription _meshLoadQueryDesc = new QueryDescription()
        .WithAll<LoadMeshComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _meshLoadQueryDesc, (Entity entity, ref LoadMeshComponent meshComp) =>
        {
            if (string.IsNullOrEmpty(meshComp.MeshPath))
            {
                LogError($"Mesh path is empty for entity #{entity.Id}");
                return;
            }

            uint loadedId = _mesh.GetOrLoadMesh(meshComp.MeshPath);
            bool isMeshChanged = false;

            if (!Core.World.Has<RenderMeshComponent>(entity))
            {
                AddComponent(entity, new RenderMeshComponent { MeshId = loadedId });
                isMeshChanged = true;
            }
            else
            {
                ref var mesh = ref Core.World.Get<RenderMeshComponent>(entity);
                if (mesh.MeshId != loadedId)
                {
                    _mesh.UnloadMesh(mesh.MeshId);
                    mesh.MeshId = loadedId;
                    isMeshChanged = true;
                }
            }

            // If mesh changed, clean up old skeleton and rebuild
            if (isMeshChanged)
            {
                ClearSkeletonHierarchy(entity);
                RebuildSkeletonHierarchy(_mesh, entity, loadedId);
            }

            LogInfo($"Loaded Mesh ID {loadedId} for entity #{entity.Id}");

            // RemoveOneShot / Persistent watcher toggle:
            RemoveComponent<LoadMeshComponent>(entity);
        });
    }

    /// <summary>
    /// Destroys all child entities (bones) tracked by the SkeletonComponent and clears component data.
    /// </summary>
    private void ClearSkeletonHierarchy(Entity entity)
    {
        if (entity.Has<SkeletonComponent>())
        {
            ref var skeleton = ref entity.Get<SkeletonComponent>();

            // Arch: Iterate and destroy tracked child bone entities explicitly
            if (skeleton.BoneEntities != null)
            {
                foreach (var boneEntity in skeleton.BoneEntities)
                {
                    if (boneEntity.IsAlive())
                    {
                        // Despawn through base class/hierarchy pipeline to trigger cleanups
                        DespawnEntity(boneEntity);
                    }
                }
            }

            RemoveComponent<SkeletonComponent>(entity);
        }

        if (entity.Has<SkinnedMeshComponent>())
            RemoveComponent<SkinnedMeshComponent>(entity);
    }

    private void RebuildSkeletonHierarchy(VulkanMeshManager meshManager, Entity entity, uint meshId)
    {
        VulkanMeshAsset? meshAsset = meshManager.GetMesh(meshId);
        if (meshAsset?.SkeletonData == null) return;

        SkeletonComponent? skeleton = SpawnSkeletonHierarchy(meshAsset.SkeletonData, entity);
        if (skeleton.HasValue)
        {
            if (entity.Has<SkeletonComponent>())
                SetComponent(entity, skeleton.Value);
            else
                AddComponent(entity, skeleton.Value);

            var skinnedMesh = new SkinnedMeshComponent
            {
                BoneTexelOffset = 0,
                FinalBoneMatrices = new Matrix4x4[meshAsset.SkeletonData.BoneCount]
            };

            if (entity.Has<SkinnedMeshComponent>())
                SetComponent(entity, skinnedMesh);
            else
                AddComponent(entity, skinnedMesh);
        }
    }

    private SkeletonComponent? SpawnSkeletonHierarchy(
        AssimpSkeletonData skeletonData,
        Entity rootEntity)
    {
        if (skeletonData.BoneCount == 0) return null;

        var boneEntities = new Entity[skeletonData.BoneCount];

        Entity rootBoneEntity = BuildBoneEntityTree(
            skeletonData.RootNode,
            skeletonData.BoneInfo,
            boneEntities,
            rootEntity
        );

        return new SkeletonComponent
        {
            RootBone = rootBoneEntity,
            BoneEntities = boneEntities
        };
    }

    private Entity BuildBoneEntityTree(
        AssimpNodeData node,
        Dictionary<string, (uint Index, Matrix4x4 InvBindPose)> boneIndexMap,
        Entity[] boneEntities,
        Entity parentEntity)
    {
        // 1. Create bone entity in Arch
        Entity boneEntity = SpawnEntity();

        // 2. Attach using explicit ParentComponent / ChildrenComponent via EntityHierarchySystem
        _hierarchy.AttachChild(parentEntity, boneEntity);

        // Decompose local transformation matrix into TRS parameters
        Matrix4x4.Decompose(node.Transformation, out Vector3 scale, out Quaternion rotation, out Vector3 translation);

        AddComponent(boneEntity, new TransformComponent
        {
            Position = translation.ToDouble(),
            Rotation = rotation,
            Scale = scale,
            WorldMatrix = Matrix4X4<double>.Identity
        });

        if (boneIndexMap.TryGetValue(node.Name, out var boneData))
        {
            AddComponent(boneEntity, new BoneComponent
            {
                BoneIndex = boneData.Index,
                InverseBindMatrix = boneData.InvBindPose,
                BoneName = node.Name
            });

            boneEntities[boneData.Index] = boneEntity;
        }

        foreach (var childNode in node.Children)
        {
            BuildBoneEntityTree(childNode, boneIndexMap, boneEntities, boneEntity);
        }

        return boneEntity;
    }
}
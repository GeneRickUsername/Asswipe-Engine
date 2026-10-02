using System.Numerics;
using System.Runtime.CompilerServices;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Bones;
using Silk.NET.Assimp;

namespace Asswipe.Engine.Extensions;

public static class SkeletonExtensions
{
    public static Entity CreateProceduralSkeleton(World world, Entity parentMesh, int boneCount)
    {
        Entity[] boneEntities = new Entity[boneCount];

        Entity previousBone = parentMesh;

        for (int i = 0; i < boneCount; i++)
        {
            // Create Bone Entity and child it to the previous bone (Hierarchy)
            Entity boneEntity = world.Entity($"Bone_{i}")
                .ChildOf(previousBone)
                .Set(new TransformComponent
                {
                    Position = new Vector3(0, 1.5f, 0), // Procedural offset along spine/limb
                    Rotation = Quaternion.Identity,
                    Scale = Vector3.One,
                    WorldMatrix = Matrix4x4.Identity
                })
                .Set(new BoneComponent
                {
                    BoneIndex = (uint) i,
                    // For a straight procedural chain, inverse bind matrix is inverse of initial local pose product
                    InverseBindMatrix = Matrix4x4.Identity
                });

            boneEntities[i] = boneEntity;
            previousBone = boneEntity;
        }

        // Attach SkinnedMeshComponent to main entity
        parentMesh.Set(new SkinnedMeshComponent
        {
            //BoneEntities = boneEntities,
            // Initialize SSBO and Descriptor Set 1 here via Vulkan Buffer Manager...
        });

        return parentMesh;
    }

    public static unsafe SkeletonComponent SpawnSkeletonHierarchy(
        World world,
        Scene* scene,
        Mesh* mesh,
        Entity rootEntity)
    {
        uint numBones = mesh->MNumBones;
        var boneEntities = new Entity[numBones];
        var boneIndexMap = new Dictionary<string, (uint Index, Matrix4x4 InvBindPose)>();

        // 1. Map bone names to indices and inverse bind pose matrices
        for (uint i = 0; i < numBones; i++)
        {
            Bone* bone = mesh->MBones[i];
            string boneName = bone->MName.AsString;

            Matrix4x4 invBindPose = Unsafe.As<Matrix4x4, Matrix4x4>(ref Unsafe.AsRef<Matrix4x4>(&bone->MOffsetMatrix));
            invBindPose = Matrix4x4.Transpose(invBindPose); // Transpose for shader alignment if needed

            boneIndexMap[boneName] = (i, invBindPose);
        }

        // 2. Build bone tree under root entity using Flecs Ecs.ChildOf
        Entity rootBoneEntity = BuildBoneEntityTree(world, scene->MRootNode, boneIndexMap, boneEntities, rootEntity);

        return new SkeletonComponent
        {
            RootBone = rootBoneEntity,
            BoneEntities = boneEntities
        };
    }

    private static unsafe Entity BuildBoneEntityTree(
        World world,
        Node* node,
        Dictionary<string, (uint Index, Matrix4x4 InvBindPose)> boneIndexMap,
        Entity[] boneEntities,
        Entity parentEntity)
    {
        string nodeName = node->MName.AsString;

        // Create bone entity directly scoped under parent using Flecs relationship
        Entity boneEntity = world.Entity(nodeName).ChildOf(parentEntity);

        // Local transform relative to parent
        Matrix4x4 localTransform = Unsafe.As<Matrix4x4, Matrix4x4>(ref Unsafe.AsRef<Matrix4x4>(&node->MTransformation));
        localTransform = Matrix4x4.Transpose(localTransform);

        boneEntity.Set(new TransformComponent { LocalMatrix = localTransform });

        // If node corresponds to a bound bone in vertex weights
        if (boneIndexMap.TryGetValue(nodeName, out var boneData))
        {
            boneEntity.Set(new BoneComponent
            {
                BoneIndex = boneData.Index,
                InverseBindMatrix = boneData.InvBindPose
            });

            boneEntities[boneData.Index] = boneEntity;
        }

        // Recursively create children
        for (uint i = 0; i < node->MNumChildren; i++)
        {
            BuildBoneEntityTree(world, node->MChildren[i], boneIndexMap, boneEntities, boneEntity);
        }

        return boneEntity;
    }
}

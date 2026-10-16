using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Silk.NET.Maths;

namespace Asswipe.Client.Extensions;

public static class SkeletonExtensions
{
    public static SkeletonComponent? SpawnSkeletonHierarchy(
        World world,
        AssimpSkeletonData skeletonData,
        Entity rootEntity)
    {
        if (skeletonData.BoneCount == 0) return null;

        var boneEntities = new Entity[skeletonData.BoneCount];

        Entity rootBoneEntity = BuildBoneEntityTree(
            world,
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

    private static Entity BuildBoneEntityTree(
        World world,
        AssimpNodeData node,
        Dictionary<string, (uint Index, Matrix4x4 InvBindPose)> boneIndexMap,
        Entity[] boneEntities,
        Entity parentEntity)
    {
        Entity boneEntity = world.Entity().SetName(node.Name).ChildOf(parentEntity);

        // Decompose local transformation matrix into TRs parameters
        Matrix4x4.Decompose(node.Transformation, out Vector3 scale, out Quaternion rotation, out Vector3 translation);

        boneEntity.Set(new TransformComponent
        {
            Position = translation.ToDouble(),
            Rotation = rotation,
            Scale = scale,
            WorldMatrix = Matrix4X4<double>.Identity
        });

        if (boneIndexMap.TryGetValue(node.Name, out var boneData))
        {
            boneEntity.Set(new BoneComponent
            {
                BoneIndex = boneData.Index,
                InverseBindMatrix = boneData.InvBindPose
            });

            boneEntities[boneData.Index] = boneEntity;
        }

        foreach (var childNode in node.Children)
        {
            BuildBoneEntityTree(world, childNode, boneIndexMap, boneEntities, boneEntity);
        }

        return boneEntity;
    }
}

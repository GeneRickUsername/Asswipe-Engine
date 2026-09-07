using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Bones;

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
                    BoneIndex = i,
                    // For a straight procedural chain, inverse bind matrix is inverse of initial local pose product
                    InverseBindMatrix = Matrix4x4.Identity
                });

            boneEntities[i] = boneEntity;
            previousBone = boneEntity;
        }

        // Attach SkinnedMeshComponent to main entity
        parentMesh.Set(new SkinnedMeshComponent
        {
            BoneEntities = boneEntities,
            // Initialize SSBO and Descriptor Set 1 here via Vulkan Buffer Manager...
        });

        return parentMesh;
    }
}

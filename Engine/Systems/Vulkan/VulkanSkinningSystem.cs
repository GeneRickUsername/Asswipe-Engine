using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Bones;
using Asswipe.Engine.Pipelines;

namespace Asswipe.Engine.Systems.Vulkan;

public sealed class VulkanSkinningSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        world.System<SkinnedMeshComponent, TransformComponent>("VulkanSkinningUpdatePass")
            .Kind<PostPhysicsPipeline>()
            .Each((e, ref skinnedMesh, ref rootTransform) =>
            {
                int numBones = skinnedMesh.BoneEntities.Length;
                Matrix4x4[] finalBoneMatrices = new Matrix4x4[numBones];

                // Compute root model's inverse matrix to bring bones to local mesh space
                Matrix4x4.Invert(rootTransform.WorldMatrix, out Matrix4x4 invRootModel);

                for (int i = 0; i < numBones; i++)
                {
                    Entity boneEntity = skinnedMesh.BoneEntities[i];
                    ref var boneComp = ref boneEntity.GetMut<BoneComponent>();
                    ref var boneTransform = ref boneEntity.GetMut<TransformComponent>();

                    // Skinning Matrix = InvModel * BoneWorld * InvBindPose
                    finalBoneMatrices[i] = boneComp.InverseBindMatrix *
                                           boneTransform.WorldMatrix *
                                           invRootModel;
                }

                // Copy matrices to mapped SSBO (Host-Coherent Memory)
                // Unsafe copy into skinnedMesh.BoneBuffer
            });
    }
}
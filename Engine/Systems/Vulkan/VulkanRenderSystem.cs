using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Pipelines;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Systems.Vulkan;

public sealed partial class VulkanRenderSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        var vk = world.Get<EngineContext>().Vk;
        var meshManager = world.Get<EngineContext>().MeshManager;
        var materialManager = world.Get<EngineContext>().MaterialManager;

        world.System<TransformComponent, RenderMeshComponent>("VulkanRenderPass")
            .Kind<RenderPipeline>()
            .Each((e, ref transform, ref meshComp) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                RenderFrameContextComponent ctx = world.Get<RenderFrameContextComponent>();
                VulkanMeshAsset? mesh = meshManager.GetMesh(meshComp.MeshId);
                if (mesh == null) return;

                CommandBuffer cmd = ctx.CommandBuffer;

                unsafe
                {
                    if (ctx.MeshPipeline.Handle == 0 || ctx.MeshPipelineLayout.Handle == 0)
                        return;

                    // 1. Bind G-Buffer Geometry Pipeline
                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, ctx.MeshPipeline);

                    // =========================================================================
                    // 2. PUSH CONSTANTS (128 Bytes: 64B Model + 64B ViewProj)
                    // =========================================================================
                    Matrix4x4[] pushData = new Matrix4x4[]
                    {
                        transform.WorldMatrix,      // Offset 0   - Model Matrix
                        ctx.ViewProjectionMatrix    // Offset 64  - ViewProjection Matrix
                    };

                    fixed (Matrix4x4* pData = pushData)
                    {
                        vk.CmdPushConstants(
                            cmd,
                            ctx.MeshPipelineLayout,
                            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                            0,
                            (uint)(sizeof(Matrix4x4) * 2), // 128 bytes
                            pData
                        );
                    }

                    // =========================================================================
                    // 3. DESCRIPTOR SET BINDING
                    // =========================================================================

                    // Set 0: Material Textures
                    DescriptorSet set0 = materialManager.DefaultMaterialDescriptorSet;
                    if (e.Has<MaterialComponent>())
                    {
                        ref var matComp = ref e.GetMut<MaterialComponent>();
                        VulkanMaterialAsset? matAsset = materialManager.Get(matComp.MaterialId);
                        if (matAsset != null)
                        {
                            set0 = matAsset.MaterialDescriptorSet;
                        }
                    }

                    // Set 1: Bone SSBO (Skinning)
                    bool isSkinned = e.Has<SkinnedMeshComponent>();
                    uint setBindingCount = isSkinned ? 2u : 1u;

                    DescriptorSet* descriptorSets = stackalloc DescriptorSet[2];
                    descriptorSets[0] = set0;

                    if (isSkinned)
                    {
                        ref var skinnedComp = ref e.GetMut<SkinnedMeshComponent>();
                        descriptorSets[1] = skinnedComp.SkinningDescriptorSet;
                    }

                    // Bind Set 0 and optionally Set 1
                    vk.CmdBindDescriptorSets(
                        cmd,
                        PipelineBindPoint.Graphics,
                        ctx.MeshPipelineLayout,
                        0,                  // firstSet = 0
                        setBindingCount,    // descriptorSetCount = 1 or 2
                        descriptorSets,
                        0,
                        null
                    );

                    // =========================================================================
                    // 4. VERTEX & INDEX BUFFERS / DRAW
                    // =========================================================================
                    Buffer vBuffer = mesh.VertexBuffer;
                    ulong offset = 0;
                    vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);

                    vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);
                    vk.CmdDrawIndexed(cmd, mesh.IndexCount, 1, 0, 0, 0);
                }
            });
    }
}
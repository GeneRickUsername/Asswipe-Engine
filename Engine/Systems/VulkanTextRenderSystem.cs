using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Systems;

public sealed partial class VulkanTextRenderSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        var vk = world.Get<EngineContext>().Vk;
        var meshManager = world.Get<EngineContext>().MeshManager;
        var materialManager = world.Get<EngineContext>().MaterialManager;

        world.System<RenderableTextMeshComponent, TransformComponent>("VulkanTextRenderPass")
            .Kind(Ecs.OnStore)
            .Each((Entity e, ref RenderableTextMeshComponent textMeshComp, ref TransformComponent transformComp) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                RenderFrameContextComponent ctx = world.Get<RenderFrameContextComponent>();
                VulkanMeshAsset? mesh = meshManager.GetMesh(textMeshComp.MeshId);

                if (mesh == null) return;

                CommandBuffer cmd = ctx.CommandBuffer;

                // 1. Compute Model-View-Projection Matrix
                Matrix4x4 mvp = transformComp.WorldMatrix * ctx.ViewProjectionMatrix;

                unsafe
                {
                    if (ctx.TextPipeline.Handle == 0 || ctx.TextPipelineLayout.Handle == 0)
                        return;

                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, ctx.TextPipeline);

                    Matrix4x4[] pushData = new Matrix4x4[]
                    {
                        transformComp.WorldMatrix,      // Offset 0   - Matches pc.model
                        ctx.ViewProjectionMatrix    // Offset 64  - Matches pc.viewProj
                    };

                    fixed (Matrix4x4* pData = pushData)
                    {
                        vk.CmdPushConstants(
                            cmd,
                            ctx.TextPipelineLayout,
                            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                            0,
                            (uint)(sizeof(Matrix4x4) * 2), // 128
                            pData
                        );
                    }

                    DescriptorSet set1 = materialManager.DefaultMaterialDescriptorSet;

                    vk.CmdBindDescriptorSets(
                        cmd,
                        PipelineBindPoint.Graphics,
                        ctx.TextPipelineLayout,
                        1, // Set Index 1
                        1,
                        &set1,
                        0,
                        null
                    );

                    // 4. Bind Vertices & Indices
                    Buffer vBuffer = mesh.VertexBuffer;
                    ulong offset = 0;
                    vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);

                    vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);
                    vk.CmdDrawIndexed(cmd, mesh.IndexCount, 1, 0, 0, 0);
                }
            });
    }
}
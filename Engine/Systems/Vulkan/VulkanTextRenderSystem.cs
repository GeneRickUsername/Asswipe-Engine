using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Pipelines;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Systems.Vulkan;

public sealed partial class VulkanTextRenderSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        var meshManager = engine.MeshManager;
        var vk = engine.Vulkan.Vk;
        var materialManager = engine.MaterialManager;
        var pipeline = engine.PipelineManager.TextPipelineBuilder;

        world.System<RenderableTextMeshComponent, TransformComponent>("VulkanTextRenderPass")
            .Kind<RenderPipeline>()
            .Each((e, ref textMeshComp, ref transformComp) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                RenderFrameContextComponent ctx = world.Get<RenderFrameContextComponent>();
                VulkanMeshAsset? mesh = meshManager.GetMesh(textMeshComp.MeshId);

                if (mesh == null) return;

                CommandBuffer cmd = ctx.CommandBuffer;

                unsafe
                {
                    if (pipeline.Pipeline.Handle == 0 || pipeline.PipelineLayout.Handle == 0)
                        return;

                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);

                    // 1. Push Model and ViewProjection matrices
                    Matrix4x4[] pushData = new Matrix4x4[]
                    {
                        transformComp.WorldMatrix.ToFloat(),      // Offset 0   - Matches pc.model
                        ctx.ViewProjectionMatrix        // Offset 64  - Matches pc.viewProj
                    };

                    fixed (Matrix4x4* pData = pushData)
                    {
                        vk.CmdPushConstants(
                            cmd,
                            pipeline.PipelineLayout,
                            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                            0,
                            (uint)(sizeof(Matrix4x4) * 2), // 128 bytes
                            pData
                        );
                    }

                    // 2. Bind Material (Set 0) and Optional Skinning (Set 1)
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

                    DescriptorSet* descriptorSets = stackalloc DescriptorSet[1];
                    descriptorSets[0] = set0;

                    vk.CmdBindDescriptorSets(
                        cmd,
                        PipelineBindPoint.Graphics,
                        pipeline.PipelineLayout,
                        0,
                        1, // Always bind 1 valid descriptor set
                        descriptorSets,
                        0,
                        null
                    );

                    // 3. Bind Vertices & Indices and Draw
                    Buffer vBuffer = mesh.VertexBuffer;
                    ulong offset = 0;
                    vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);
                    vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);
                    vk.CmdDrawIndexed(cmd, mesh.IndexCount, 1, 0, 0, 0);
                }
            });
    }
}

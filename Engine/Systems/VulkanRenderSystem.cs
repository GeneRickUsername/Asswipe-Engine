using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Systems;

public sealed partial class VulkanRenderSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        var vk = world.Get<EngineContext>().Vk;
        var meshManager = world.Get<EngineContext>().MeshManager;
        var materialManager = world.Get<EngineContext>().MaterialManager;

        world.System<TransformComponent, MeshComponent>("VulkanRenderPass")
            .Kind(Ecs.OnStore)
            .Each((Entity e, ref TransformComponent transform, ref MeshComponent meshComp) =>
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

                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, ctx.MeshPipeline);

                    // =========================================================================
                    // 1. PUSH CONSTANTS FIX (128 Bytes: 64B Model + 64B ViewProj)
                    // =========================================================================
                    Matrix4x4[] pushData = new Matrix4x4[]
                    {
                        transform.WorldMatrix,      // Offset 0   - Matches pc.model
                        ctx.ViewProjectionMatrix    // Offset 64  - Matches pc.viewProj
                    };

                    fixed (Matrix4x4* pData = pushData)
                    {
                        vk.CmdPushConstants(
                            cmd,
                            ctx.MeshPipelineLayout,
                            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                            0,
                            (uint)(sizeof(Matrix4x4) * 2), // 128
                            pData
                        );
                    }

                    // =========================================================================
                    // 2. DESCRIPTOR SET BINDINGS (Set 0 Global/Empty + Set 1 Material)
                    // =========================================================================

                    // Bind Set 1 (Material Descriptor Set)
                    DescriptorSet set1 = materialManager.DefaultMaterialDescriptorSet;
                    if (e.Has<MaterialComponent>())
                    {
                        ref var matComp = ref e.GetMut<MaterialComponent>();
                        VulkanMaterialAsset? matAsset = materialManager.Get(matComp.MaterialId);
                        if (matAsset != null)
                        {
                            set1 = matAsset.MaterialDescriptorSet;
                        }
                    }
                    else
                    {
                        set1 = materialManager.DefaultMaterialDescriptorSet;
                    }

                    vk.CmdBindDescriptorSets(
                        cmd,
                        PipelineBindPoint.Graphics,
                        ctx.MeshPipelineLayout,
                        1, // Set Index 1
                        1,
                        &set1,
                        0,
                        null
                    );

                    // =========================================================================
                    // 3. VERTEX & INDEX BUFFERS / DRAW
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
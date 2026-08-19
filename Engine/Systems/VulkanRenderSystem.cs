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

        // Render pass matches entities with Transform, Mesh, and optional Material
        world.System<TransformComponent, MeshComponent>("VulkanRenderPass")
            .Kind(Ecs.OnStore)
            .Each((Entity e, ref TransformComponent transform, ref MeshComponent meshComp) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                RenderFrameContextComponent ctx = world.Get<RenderFrameContextComponent>();
                VulkanMeshAsset? mesh = meshManager.GetMesh(meshComp.MeshId);
                if (mesh == null) return;

                CommandBuffer cmd = ctx.CommandBuffer;
                Matrix4x4 mvp = transform.WorldMatrix * ctx.ViewProjectionMatrix;
                Matrix4x4[] pushData = new Matrix4x4[]
                    {
                        transform.WorldMatrix,      // Offset 0   - Matches pc.model
                        ctx.ViewProjectionMatrix    // Offset 64  - Matches pc.viewProj
                    };

                unsafe
                {
                    if (ctx.MeshPipeline.Handle == 0 || ctx.MeshPipelineLayout.Handle == 0)
                        return;

                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, ctx.MeshPipeline);


                    // --- Push Constants Fix ---
                    // Ensures size matching sizeof(Matrix4x4) (64 bytes)
                    vk.CmdPushConstants(
                        cmd,
                        ctx.MeshPipelineLayout,
                        ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                        0,
                        (uint)sizeof(Matrix4x4),
                        &mvp
                    );

                    // --- Descriptor Set 1 Bind Fix ---
                    if (e.Has<MaterialComponent>())
                    {
                        ref var matComp = ref e.GetMut<MaterialComponent>();
                        VulkanMaterialAsset? matAsset = materialManager.Get(matComp.MaterialId);

                        if (matAsset != null)
                        {
                            DescriptorSet set1 = matAsset.MaterialDescriptorSet;
                            vk.CmdBindDescriptorSets(
                                cmd,
                                PipelineBindPoint.Graphics,
                                ctx.MeshPipelineLayout,
                                1, // Set index 1 (Material Set)
                                1,
                                &set1,
                                0,
                                null
                            );
                        }
                    }
                    else
                    {
                        var defaultMatAsset = materialManager.DefaultMaterialDescriptorSet;
                        vk.CmdBindDescriptorSets(
                            cmd,
                            PipelineBindPoint.Graphics,
                            ctx.MeshPipelineLayout,
                            1, // Set index 1 (Material Set)
                            1,
                            &defaultMatAsset,
                            0,
                            null
                        );
                    }

                    // Bind Vertex Buffer
                    Buffer vBuffer = mesh.VertexBuffer;
                    ulong offset = 0;
                    vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);

                    // Bind Index Buffer & Draw
                    vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);
                    vk.CmdDrawIndexed(cmd, mesh.IndexCount, 1, 0, 0, 0);
                }
            });
    }
}
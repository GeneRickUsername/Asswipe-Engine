using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Pipelines;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Systems.Graphics;

public sealed partial class VulkanShadowRenderSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        var vk = world.Get<EngineContext>().Vk;
        var meshManager = world.Get<EngineContext>().MeshManager;

        world.System<TransformComponent, MeshComponent>("VulkanShadowPass")
            .Kind<ShadowPipeline>()
            .Each((e, ref transform, ref meshComp) =>
            {
                if (!world.Has<ShadowFrameContextComponent>()) return;

                ShadowFrameContextComponent ctx = world.Get<ShadowFrameContextComponent>();
                VulkanMeshAsset? mesh = meshManager.GetMesh(meshComp.MeshId);
                if (mesh == null) return;

                CommandBuffer cmd = ctx.CommandBuffer;

                unsafe
                {
                    if (ctx.ShadowPipeline.Handle == 0 || ctx.ShadowPipelineLayout.Handle == 0)
                        return;

                    // 1. Bind Shadow Pipeline
                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, ctx.ShadowPipeline);

                    // 2. Bind Light Space ViewProj Descriptor Set (Set 1) if present
                    if (ctx.ShadowSet.Handle != 0)
                    {
                        DescriptorSet set1 = ctx.ShadowSet;
                        vk.CmdBindDescriptorSets(
                            cmd,
                            PipelineBindPoint.Graphics,
                            ctx.ShadowPipelineLayout,
                            0   , // set 1
                            1,
                            &set1,
                            0,
                            null
                        );
                    }

                    // 3. Push Constants (64 Bytes: Model Matrix Only)
                    Matrix4x4 modelMatrix = transform.WorldMatrix;
                    vk.CmdPushConstants(
                        cmd,
                        ctx.ShadowPipelineLayout,
                        ShaderStageFlags.VertexBit,
                        0,
                        (uint)sizeof(Matrix4x4), // 64 bytes
                        &modelMatrix
                    );

                    // 4. Bind Buffers & Draw Mesh
                    Buffer vBuffer = mesh.VertexBuffer;
                    ulong offset = 0;
                    vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);

                    vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);
                    vk.CmdDrawIndexed(cmd, mesh.IndexCount, 1, 0, 0, 0);
                }
            });
    }
}
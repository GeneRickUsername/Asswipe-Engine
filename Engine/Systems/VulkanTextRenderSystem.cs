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

        world.System<RenderableTextMeshComponent, TransformComponent>("VulkanTextRenderPass")
            .Kind(Ecs.OnStore)
            .Each((Entity e, ref RenderableTextMeshComponent textMeshComp, ref TransformComponent transformComp) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                RenderFrameContextComponent ctx = world.Get<RenderFrameContextComponent>();
                VulkanMeshAsset? mesh = meshManager.GetMesh(textMeshComp.MeshId);

                if (mesh == null) return;
                
                CommandBuffer cmd = ctx.CommandBuffer;

                // 1. Calculate 3D MVP Matrix using World Matrix and Camera ViewProjection
                Matrix4x4 mvp = transformComp.WorldMatrix * ctx.ViewProjectionMatrix;
                
                unsafe
                {
                    if (ctx.MeshPipeline.Handle == 0 || ctx.MeshPipelineLayout.Handle == 0)
                        return;
                    
                    // 2. Bind the 3D Text Pipeline
                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, ctx.TextPipeline);

                    // 3. Push MVP matrix to vertex shader
                    vk.CmdPushConstants(
                        cmd,
                        ctx.TextPipelineLayout,
                        ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                        0,
                        (uint)sizeof(Matrix4x4),
                        &mvp
                    );

                    // 4. Bind Vertices & Indices
                    Buffer vBuffer = mesh.VertexBuffer;
                    ulong offset = 0;
                    vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);
                    vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);

                    // 5. Draw Text Mesh
                    vk.CmdDrawIndexed(cmd, mesh.IndexCount, 1, 0, 0, 0);
                }
            });
    }
}
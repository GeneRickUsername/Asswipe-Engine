using System.Numerics;
using Asswipe.Engine.Components;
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

        world.System<TransformComponent, MeshComponent>("VulkanRenderPass")
            .Kind(Ecs.OnStore) // Render phase step
            .Each((Entity e, ref TransformComponent transform, ref MeshComponent meshComp) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                RenderFrameContextComponent ctx = world.Get<RenderFrameContextComponent>();
                VulkanMeshAsset? mesh = meshManager.GetMesh(meshComp.MeshId);

                if (mesh == null) return;

                CommandBuffer cmd = ctx.CommandBuffer;
                Matrix4x4 mvp = transform.WorldMatrix * ctx.ViewProjectionMatrix;

                unsafe
                {
                    if (ctx.MeshPipeline.Handle == 0 || ctx.MeshPipelineLayout.Handle == 0)
                    {
                        return;
                    }
                    // Pass MVP Matrix to Shader via Push Constants
                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, ctx.MeshPipeline);
                    vk.CmdPushConstants(
                        cmd,
                        ctx.MeshPipelineLayout,
                        ShaderStageFlags.VertexBit,
                        0,
                        (uint)sizeof(Matrix4x4),
                        &mvp
                    );
                    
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
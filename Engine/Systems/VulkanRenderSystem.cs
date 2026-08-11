using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Graphics;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Systems;

public class VulkanRenderSystem : IEntitySystem
{
    private readonly Vk _vk;
    private readonly VulkanMeshManager _meshManager;

    public VulkanRenderSystem(Vk vk, VulkanMeshManager meshManager)
    {
        _vk = vk;
        _meshManager = meshManager;
    }

    public void RegisterSystem(World world)
    {
        // Flecs System executed during the render phase
        world.System<TransformComponent, MeshComponent>("VulkanRenderPass")
            .Kind(Ecs.OnStore) // Render phase step
            .Each((Entity e, ref TransformComponent transform, ref MeshComponent meshComp) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                RenderFrameContextComponent ctx = world.Get<RenderFrameContextComponent>();
                VulkanMeshAsset? mesh = _meshManager.GetMesh(meshComp.MeshId);

                if (mesh == null) return;

                CommandBuffer cmd = ctx.CommandBuffer;
                Matrix4x4 mvp = transform.WorldMatrix * ctx.ViewProjectionMatrix;

                unsafe
                {
                    // Pass MVP Matrix to Shader via Push Constants
                    _vk.CmdPushConstants(
                        cmd,
                        ctx.PipelineLayout,
                        ShaderStageFlags.VertexBit,
                        0,
                        (uint)sizeof(Matrix4x4),
                        &mvp
                    );

                    // Bind Vertex Buffer
                    Buffer vBuffer = mesh.VertexBuffer;
                    ulong offset = 0;
                    _vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);

                    // Bind Index Buffer & Draw
                    _vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);
                    _vk.CmdDrawIndexed(cmd, mesh.IndexCount, 1, 0, 0, 0);
                }
            });
    }
}
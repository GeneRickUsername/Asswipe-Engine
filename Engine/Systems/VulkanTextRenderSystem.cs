using System.Numerics;
using Asswipe.Engine.Components;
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

        world.System<TextComponent, TransformComponent>("VulkanTextRenderPass")
            .Kind(Ecs.OnStore)
            .Each((Entity e, ref TextComponent textComp, ref TransformComponent transformComp) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                // Ensure a valid mesh ID exists (stored on or linked via text component/asset system)
                if (!e.Has<RenderableTextMeshComponent>()) return;
                var textMeshComp = e.Get<RenderableTextMeshComponent>();

                RenderFrameContextComponent ctx = world.Get<RenderFrameContextComponent>();
                VulkanMeshAsset? mesh = meshManager.GetMesh(textMeshComp.MeshId);

                if (mesh == null) return;

                CommandBuffer cmd = ctx.CommandBuffer;

                // 1. Create Orthographic Projection matrix (Screen Space: 0,0 at Top-Left)
                float width = ctx.ViewportWidth;
                float height = ctx.ViewportHeight;

                Matrix4x4 projection = Matrix4x4.CreateOrthographicOffCenter(0, width, height, 0, -1.0f, 1.0f);

                // Combine TransformComponent world position & scale with fallback to ScreenPosition
                Vector3 pos = transformComp.Position != Vector3.Zero 
                    ? transformComp.Position 
                    : new Vector3(textComp.ScreenPosition, 0);

                // Calculate font scale multiplier if fontSize is specified
                float fontScale = textComp.FontSize > 0 ? textComp.FontSize : 1.0f;
                Vector3 scale = transformComp.Scale * fontScale;

                Matrix4x4 model = Matrix4x4.CreateScale(scale) *
                                  Matrix4x4.CreateFromQuaternion(transformComp.Rotation) *
                                  Matrix4x4.CreateTranslation(pos);

                Matrix4x4 mvp = model * projection;

                unsafe
                {
                    // 2. Bind the Text Curve Pipeline (Loop-Blinn Shader Pipeline)
                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, ctx.TextPipeline);

                    // 3. Push MVP matrix
                    vk.CmdPushConstants(
                        cmd,
                        ctx.TextPipelineLayout,
                        ShaderStageFlags.VertexBit,
                        0,
                        (uint)sizeof(Matrix4x4),
                        &mvp
                    );

                    // 4. Bind Vertices & Indices
                    Buffer vBuffer = mesh.VertexBuffer;
                    ulong offset = 0;
                    vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);
                    vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);

                    // 5. Draw Text
                    vk.CmdDrawIndexed(cmd, mesh.IndexCount, 1, 0, 0, 0);
                }
            });
    }
}
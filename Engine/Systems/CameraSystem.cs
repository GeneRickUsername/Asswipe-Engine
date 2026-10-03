using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Pipelines;

namespace Asswipe.Engine.Systems;

public sealed class CameraSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        world.System<TransformComponent, CameraComponent>()
            .Kind<PostPhysicsPipeline>()
            .Each((ref TransformComponent transform, ref CameraComponent camera) =>
            {
                if (!camera.IsActive) return;

                // Read screen dimensions from the global frame context
                if (!world.Has<RenderFrameContextComponent>()) return;
                ref var frameCtx = ref world.GetMut<RenderFrameContextComponent>();

                float width = frameCtx.ViewportWidth;
                float height = frameCtx.ViewportHeight;
                if (width <= 0 || height <= 0) return;

                float aspectRatio = width / height;

                // Compute View Matrix from Camera Transform
                Vector3 position = transform.WorldMatrix.Translation;
                Vector3 forward = Vector3.TransformNormal(-Vector3.UnitZ, transform.WorldMatrix);
                Vector3 up = Vector3.TransformNormal(Vector3.UnitY, transform.WorldMatrix);

                Matrix4x4 view = Matrix4x4.CreateLookAt(position, position + forward, up);

                float fov = (float)(Math.Clamp(camera.FieldOfView * Math.PI / 180, 0.001f, MathF.PI - 0.001f));
                // Compute Projection Matrix
                Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(
                    fov,
                    aspectRatio,
                    camera.NearClip,
                    camera.FarClip
                );

                // Flip Y for Vulkan coordinate space
                proj.M22 *= -1;

                // Pass computed matrix to the frame context for rendering systems
                frameCtx.ViewProjectionMatrix = view * proj;

                if (!Matrix4x4.Invert(frameCtx.ViewProjectionMatrix, out frameCtx.DeferredLightingPushConstants.InvViewProj))
                    LogWarning($"Failed to invert matrix {frameCtx.ViewProjectionMatrix}");
                frameCtx.DeferredLightingPushConstants.CameraView = new Vector4(position, 1);
            });
    }
}
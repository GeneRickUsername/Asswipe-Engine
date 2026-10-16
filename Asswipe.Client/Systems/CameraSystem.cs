using System.Numerics;

using Asswipe.Shared.Components.Context;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Pipelines;
using Silk.NET.Maths;
using Asswipe.Components.Context;

namespace Asswipe.Client.Systems;

public sealed class CameraSystem : EntitySystem
{
    private Query<CameraComponent, TransformComponent> _cameraQuery = default!;

    public override void RegisterSystem()
    {
        _cameraQuery = World.Query<CameraComponent, TransformComponent>();

        World.System("CameraSystem")
            .Kind<PostPhysicsPipeline>()
            .Run((Iter it) =>
            {
                if (!World.Has<RenderFrameContextComponent>()) return;
                ref var frameCtx = ref World.GetMut<RenderFrameContextComponent>();

                float width = frameCtx.ViewportWidth;
                float height = frameCtx.ViewportHeight;
                if (width <= 0 || height <= 0) return;

                float aspectRatio = width / height;

                var cameraData = GetCamera();
                if (cameraData.entity == Entity.Null() || cameraData.camera is not { } cameraComp || cameraData.transform is not { } transform)
                    return;

                var position = transform.WorldMatrix.GetTranslation();
                var forward = Vector3D.TransformNormal(-Vector3D<double>.UnitZ, transform.WorldMatrix);
                var up = Vector3D.TransformNormal(Vector3D<double>.UnitY, transform.WorldMatrix);

                var view = Matrix4X4.CreateLookAt(position, position + forward, up);

                float fov = (float)(Math.Clamp(cameraComp.FieldOfView * Math.PI / 180, 0.001f, MathF.PI - 0.001f));
                var proj = Matrix4X4.CreatePerspectiveFieldOfView(
                    (double)fov,
                    (double)aspectRatio,
                    cameraComp.NearClip,
                    cameraComp.FarClip
                );

                // Flip Y for Vulkan coordinate space
                proj.M22 *= -1;

                frameCtx.ViewProjectionMatrix = (view * proj).ToFloat();

                if (!Matrix4x4.Invert(frameCtx.ViewProjectionMatrix, out frameCtx.DeferredLightingPushConstants.InvViewProj))
                    LogWarning($"Failed to invert matrix {frameCtx.ViewProjectionMatrix}");

                frameCtx.DeferredLightingPushConstants.CameraView = new Vector4(position.ToFloat(), 1);
            });
    }

    /// <summary>
    /// Finds and returns the active camera entity using the cached query.
    /// </summary>
    public (Entity entity, CameraComponent? camera, TransformComponent? transform) GetCamera()
    {
        Entity activeEntity = Entity.Null();
        CameraComponent? activeCam = null;
        TransformComponent? activeTransform = null;

        _cameraQuery.Each((Entity e, ref CameraComponent cam, ref TransformComponent transform) =>
        {
            if (cam.IsActive && activeEntity == Entity.Null())
            {
                activeEntity = e;
                activeCam = cam;
                activeTransform = transform;
            }
        });

        _cachedCamera = activeEntity;
        return (activeEntity, activeCam, activeTransform);
    }

    public Vector3D<double> GetCameraWorldPosition()
    {
        var camera = GetCamera();
        if (camera.transform is not { } transform)
            return Vector3D<double>.Zero;

        return transform.WorldMatrix.GetTranslation();
    }
}

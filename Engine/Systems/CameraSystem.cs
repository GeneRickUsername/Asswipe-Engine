using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Pipelines;
using Silk.NET.Maths;

namespace Asswipe.Engine.Systems;

public sealed class CameraSystem : EntitySystem
{
    private (Entity cameraEntity, CameraComponent? camera, TransformComponent? transform) _camera = (Entity.Null(), null, null);
    private Query<CameraComponent, TransformComponent> _cameraQuery = default!;

    public override void RegisterSystem()
    {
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

                var camera = GetCamera();
                if (camera.Item1 == Entity.Null() || camera.Item2 is not { } cameraComp || camera.Item3 is not { } transform)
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
    /// Finds and returns the active camera entity. Returns (Entity.Null(), null, null) if nothing is found.
    /// </summary>
    public (Entity, CameraComponent?, TransformComponent?) GetCamera()
    {
        if (_camera.cameraEntity is { } camera && camera.Get<CameraComponent>().GetHashCode() == _camera.camera?.GetHashCode() && camera.Get<TransformComponent>().GetHashCode() == _camera.transform?.GetHashCode())
            return _camera;

        _camera.cameraEntity = Entity.Null();
        _camera.camera = null;
        _camera.transform = null;
        _cameraQuery = World.Query<CameraComponent, TransformComponent>();
        _cameraQuery.Each((Entity e, ref CameraComponent cam, ref TransformComponent transform) =>
        {
            if (cam.IsActive && _camera.cameraEntity is { } cameraEnt && cameraEnt != e)
            {
                _camera.cameraEntity = e;
                _camera.camera = cam;
                _camera.transform = transform;
            }
        });

        return _camera;
    }
}
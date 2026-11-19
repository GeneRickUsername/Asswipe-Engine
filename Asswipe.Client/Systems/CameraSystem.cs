using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems;

public sealed class CameraSystem : EntitySystem
{
    // Arch: Define a declarative QueryDescription instead of Query<T1, T2>
    private readonly QueryDescription _cameraQueryDesc = new QueryDescription()
        .WithAll<CameraComponent, TransformComponent>();

    // Wire to the PostPhysics phase as requested by your pipeline layout
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    public override void RegisterSystem()
    {
        // Arch queries are executed on-demand via world.Query using descriptions.
    }

    public override void Update(float deltaTime)
    {
        float width = RenderFrameContext.ViewportWidth;
        float height = RenderFrameContext.ViewportHeight;
        if (width <= 0 || height <= 0) return;

        float aspectRatio = width / height;

        var cameraData = GetCamera();
        if (cameraData.entity == default || cameraData.camera is not { } cameraComp || cameraData.transform is not { } transform)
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

        proj.M22 *= -1; // Flip Y for Vulkan

        RenderFrameContext.ViewProjectionMatrix = (view * proj).ToFloat();

        if (!Matrix4x4.Invert(RenderFrameContext.ViewProjectionMatrix, out RenderFrameContext.DeferredLightingPushConstants.InvViewProj))
            LogWarning($"Failed to invert matrix {RenderFrameContext.ViewProjectionMatrix}");

        RenderFrameContext.DeferredLightingPushConstants.CameraView = new Vector4(position.ToFloat(), 1);
    }

    /// <summary>
    /// Finds and returns the active camera entity using Arch's world query.
    /// </summary>
    public (Entity entity, CameraComponent? camera, TransformComponent? transform) GetCamera()
    {
        Entity activeEntity = default; // Arch uses default(Entity) instead of Entity.Null()
        CameraComponent? activeCam = null;
        TransformComponent? activeTransform = null;

        Core.World.Query(in _cameraQueryDesc, (Entity e, ref CameraComponent cam, ref TransformComponent transform) =>
        {
            if (cam.IsActive && activeEntity == default)
            {
                activeEntity = e;
                activeCam = cam;
                activeTransform = transform;
            }
        });

        return (activeEntity, activeCam, activeTransform);
    }

    public Vector3D<double> GetCameraWorldPosition(World world)
    {
        var camera = GetCamera();
        if (camera.transform is not { } transform)
            return Vector3D<double>.Zero;

        return transform.WorldMatrix.GetTranslation();
    }
}
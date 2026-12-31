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

    private Entity _resting = Entity.Null;

    /// <summary>Looks through a camera that isn't active until there is one that is.</summary>
    public void Rest(Entity camera) => _resting = camera;

    public override void RegisterSystem()
    {
        // Arch queries are executed on-demand via world.Query using descriptions.
    }

    private static void SetEye(Vector3D<double> position)
    {
        RenderFrameContext.Eye = position;
        RenderFrameContext.CameraPosition = position.ToFloat();
        RenderFrameContext.DeferredLightingPushConstants.CameraView = new Vector4(position.ToFloat(), 1);
    }

    public override void Update(float deltaTime)
    {
        float width = RenderFrameContext.ViewportWidth;
        float height = RenderFrameContext.ViewportHeight;
        if (width <= 0 || height <= 0) return;

        float aspectRatio = width / height;

        var cameraData = GetCamera();
        if (cameraData.entity != default) _resting = Entity.Null;
        else if (_resting != Entity.Null && Core.World.IsAlive(_resting))
            cameraData = (_resting, _resting.Get<CameraComponent>(), _resting.Get<TransformComponent>());
        if (cameraData.entity == default || cameraData.camera is not { } cameraComp || cameraData.transform is not { } transform)
            return;

        var position = transform.WorldMatrix.GetTranslation();
        var forward = Vector3D.TransformNormal(-Vector3D<double>.UnitZ, transform.WorldMatrix);
        var up = Vector3D.TransformNormal(Vector3D<double>.UnitY, transform.WorldMatrix);

        float fov = (float)(Math.Clamp(cameraComp.FieldOfView * Math.PI / 180, 0.001f, MathF.PI - 0.001f));
        SetEye(position);
        RenderFrameContext.ViewFromEye = ViewFromEye(forward, up, fov, aspectRatio, cameraComp.NearClip, cameraComp.FarClip);
        RenderFrameContext.ViewProjectionMatrix = RenderFrameContext.ViewProjectionFrom(default);
        if (!FromPicture(RenderFrameContext.ViewFromEye, out RenderFrameContext.DeferredLightingPushConstants.InvViewProj))
            LogWarning($"Failed to invert matrix {RenderFrameContext.ViewFromEye}");



        Vector3 f = Vector3.Normalize(forward.ToFloat());
        Vector3 u = Vector3.Normalize(up.ToFloat());

        RenderFrameContext.CameraForward = f;
        RenderFrameContext.CameraRight = Vector3.Normalize(Vector3.Cross(f, u));
        RenderFrameContext.CameraUp = Vector3.Cross(RenderFrameContext.CameraRight, f);
        RenderFrameContext.CameraNear = (float)cameraComp.NearClip;
        RenderFrameContext.CameraFar = (float)cameraComp.FarClip;
        RenderFrameContext.CameraFovY = fov;
        RenderFrameContext.CameraAspect = aspectRatio;
    }

    /// <summary>View and projection for places measured from the camera.</summary>
    public static Matrix4X4<double> ViewFromEye(in Vector3D<double> forward, in Vector3D<double> up, double fov, double aspect, double near, double far)
    {
        var projection = Matrix4X4.CreatePerspectiveFieldOfView(fov, aspect, near, far);
        projection.M22 *= -1; // Flip Y for Vulkan

        // Reversed Z: the near plane maps to depth 1 and the far plane to 0 (z' = w - z), which spreads the 32-bit float
        // depth's precision evenly with distance instead of crowding it next to the camera. The g-buffer clears depth to
        // 0 and tests with Greater; a depth of 0 in the lighting pass is the sky.
        return Matrix4X4.CreateLookAt(default, forward, up) * ReverseDepth(projection);
    }

    /// <summary>The way back from the picture to places measured from the camera. Inverted as doubles: with floats the error is many pixels.</summary>
    public static bool FromPicture(in Matrix4X4<double> viewFromEye, out Matrix4x4 back)
    {
        bool works = Matrix4X4.Invert(viewFromEye, out var exact);
        back = works ? exact.ToFloat() : Matrix4x4.Identity;
        return works;
    }

    /// <summary>
    /// Turns a 0..1 depth projection into a reversed-Z one (row-vector convention, clip = v * P): z' = w - z.
    /// </summary>
    public static Matrix4X4<double> ReverseDepth(Matrix4X4<double> p)
    {
        p.M13 = p.M14 - p.M13;
        p.M23 = p.M24 - p.M23;
        p.M33 = p.M34 - p.M33;
        p.M43 = p.M44 - p.M43;
        return p;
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
using System.Numerics;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Context;

public static class RenderFrameContext
{
    public static CommandBuffer CommandBuffer;
    public static Matrix4x4 ViewProjectionMatrix;
    public static Matrix4x4 LightSpaceMatrix;
    public static int ViewportHeight;
    public static int ViewportWidth;
    public static LightBufferContext LightBufferContext;
    public static DeferredLightingPushConstants DeferredLightingPushConstants;
    public static uint GlobalInstanceOffset;

    /// <summary>Active camera this frame (CameraSystem): world position, unit forward / right / up, clip planes, vertical FOV (radians), aspect.</summary>
    public static Vector3 CameraPosition;
    public static Vector3 CameraForward = -Vector3.UnitZ;
    public static Vector3 CameraRight = Vector3.UnitX;
    public static Vector3 CameraUp = Vector3.UnitY;
    /// <summary>Where the camera is, exactly, and what it sees from there: world axes, with the camera at 0.</summary>
    public static Vector3D<double> Eye;
    /// <summary>The map editor flies in the main map's coordinates even across other space slots.</summary>
    public static bool MapEditorView;
    public static Matrix4X4<double> ViewFromEye = Matrix4X4<double>.Identity;
    public static float CameraNear = 0.05f;
    public static float CameraFar = 5000f;
    public static float CameraFovY = 1f;
    public static float CameraAspect = 16f / 9f;
    /// <summary>When &gt; 0, overrides deltaTime for simulation compute systems (LocalFluid / SurfaceInteraction) so render-bypass frames never double-step or drop sim time.</summary>
    public static float SimComputeDeltaTime;

    /// <summary>What the camera sees, for places measured from a point near it. Far from the world's origin floats are too coarse for world places
    /// (<see cref="ViewProjectionMatrix"/>): what is drawn with those shakes.</summary>
    public static Matrix4x4 ViewProjectionFrom(in Vector3D<double> origin) => (Matrix4X4.CreateTranslation(origin - Eye) * ViewFromEye).ToFloat();
}

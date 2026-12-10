using System.Numerics;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Graphics.Buffers;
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
    public static float CameraNear = 0.05f;
    public static float CameraFar = 5000f;
    public static float CameraFovY = 1f;
    public static float CameraAspect = 16f / 9f;
}

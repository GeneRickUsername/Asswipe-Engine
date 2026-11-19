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
}

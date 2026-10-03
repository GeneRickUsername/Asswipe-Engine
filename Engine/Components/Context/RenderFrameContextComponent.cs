using System.Numerics;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Graphics.Buffers;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Engine.Components.Context;

public struct RenderFrameContextComponent
{
    public CommandBuffer CommandBuffer;
    public Matrix4x4 ViewProjectionMatrix;
    public Matrix4x4 LightSpaceMatrix;
    public int ViewportHeight;
    public int ViewportWidth;
    public LightBufferContext LightBufferContext;
    public DeferredLightingPushConstants DeferredLightingPushConstants;
    public uint GlobalInstanceOffset;
}
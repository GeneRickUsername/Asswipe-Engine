using System.Numerics;

using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Graphics.Buffers;
using Silk.NET.Vulkan;

namespace Asswipe.Shared.Components.Context;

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

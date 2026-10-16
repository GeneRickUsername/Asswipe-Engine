using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Engine;
using Asswipe.Shared.Components.Graphics;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Components.Context;

public struct RenderFrameContextComponent : IComponent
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

using System.Numerics;
using Asswipe.Engine.Graphics.Buffers;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Engine.Components.Graphics;

public struct RenderFrameContextComponent : IComponent
{
    public CommandBuffer CommandBuffer;
    public Pipeline MeshPipeline;
    public PipelineLayout MeshPipelineLayout;
    public Pipeline TextPipeline;
    public PipelineLayout TextPipelineLayout;
    public DescriptorSet ShadowSet;
    public Pipeline ShadowPipeline;
    public PipelineLayout ShadowPipelineLayout;
    public Matrix4x4 ViewProjectionMatrix;
    public Matrix4x4 LightSpaceMatrix;
    public int ViewportHeight;
    public int ViewportWidth;
    public LightBufferContext LightBufferContext;
    public DeferredLightingPushConstants DeferredLightingPushConstants;
}
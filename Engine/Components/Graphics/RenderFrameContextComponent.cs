using System.Numerics;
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
    public Matrix4x4 ViewProjectionMatrix;
    public int ViewportHeight;
    public int ViewportWidth;
    public LightBufferContext LightBufferContext;
}
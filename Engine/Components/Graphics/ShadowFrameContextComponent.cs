using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Engine.Components.Graphics;

public struct ShadowFrameContextComponent
{
    public CommandBuffer CommandBuffer;
    public Pipeline ShadowPipeline;
    public PipelineLayout ShadowPipelineLayout;
    public DescriptorSet ShadowSet;
}

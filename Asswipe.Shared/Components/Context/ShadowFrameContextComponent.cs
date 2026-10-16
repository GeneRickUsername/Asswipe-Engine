using Pipeline = Silk.NET.Vulkan.Pipeline;
using Silk.NET.Vulkan;

namespace Asswipe.Shared.Components.Context;

public struct ShadowFrameContextComponent
{
    public CommandBuffer CommandBuffer;
    public Pipeline ShadowPipeline;
    public PipelineLayout ShadowPipelineLayout;
    public DescriptorSet ShadowSet;
}

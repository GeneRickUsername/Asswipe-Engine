using Asswipe.Engine;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Client.Components.Context;

public struct ShadowFrameContextComponent : IComponent
{
    public CommandBuffer CommandBuffer;
    public Pipeline ShadowPipeline;
    public PipelineLayout ShadowPipelineLayout;
    public DescriptorSet ShadowSet;
}

using System.Numerics;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Client.Context;

public static class ShadowFrameContextComponent
{
    public static CommandBuffer CommandBuffer;
    public static Pipeline ShadowPipeline;
    public static PipelineLayout ShadowPipelineLayout;
    public static DescriptorSet ShadowSet;
    public static Matrix4x4 LightViewProj;
}

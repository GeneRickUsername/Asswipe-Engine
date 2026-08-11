using System.Numerics;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Components;

public struct RenderFrameContextComponent : IComponent
{
    public CommandBuffer CommandBuffer;
    public PipelineLayout PipelineLayout;
    public Matrix4x4 ViewProjectionMatrix;
}
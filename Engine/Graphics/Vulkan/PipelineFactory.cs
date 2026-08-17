using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics.Vulkan;

public static class PipelineFactory
{
    // Creates standard 3D Mesh Pipeline (Position, Normal, UV)
    public static VulkanPipelineBuilder CreateStandard3DPipeline(
        Vk vk, Device device,
        byte[] vertShader, byte[] fragShader,
        Format colorFormat, Format depthFormat)
    {
        var builder = new VulkanPipelineBuilder(vk, device);

        var binding = new VertexInputBindingDescription
        {
            Binding = 0,
            Stride = 32, // Position (12) + Normal (12) + UV (8)
            InputRate = VertexInputRate.Vertex
        };

        Span<VertexInputAttributeDescription> attributes = stackalloc VertexInputAttributeDescription[]
        {
            new VertexInputAttributeDescription { Binding = 0, Location = 0, Format = Format.R32G32B32Sfloat, Offset = 0 },  // Position
            new VertexInputAttributeDescription { Binding = 0, Location = 1, Format = Format.R32G32B32Sfloat, Offset = 12 }, // Normal
            new VertexInputAttributeDescription { Binding = 0, Location = 2, Format = Format.R32G32Sfloat, Offset = 24 }    // UV
        };

        builder.BuildPipeline(vertShader, fragShader, colorFormat, binding, attributes, depthFormat, depthWrite: true);
        return builder;
    }

    // Creates 3D Text Pipeline (Position, UV/CurveData, Color)
    public static VulkanPipelineBuilder Create3DTextPipeline(
        Vk vk, Device device,
        byte[] vertShader, byte[] fragShader,
        Format colorFormat, Format depthFormat)
    {
        var builder = new VulkanPipelineBuilder(vk, device);

        var binding = new VertexInputBindingDescription
        {
            Binding = 0,
            Stride = (uint)Unsafe.SizeOf<TextCurveVertex>(),
            InputRate = VertexInputRate.Vertex
        };

        var attributes = new VertexInputAttributeDescription[]
        {
            new() { Location = 0, Binding = 0, Format = Format.R32G32B32Sfloat, Offset = 0 },
            new() { Location = 1, Binding = 0, Format = Format.R32G32B32Sfloat, Offset = (uint)Marshal.OffsetOf<TextCurveVertex>(nameof(TextCurveVertex.Normal)) },
            new() { Location = 2, Binding = 0, Format = Format.R32G32Sfloat, Offset = (uint)Marshal.OffsetOf<TextCurveVertex>(nameof(TextCurveVertex.UV)) },
            new() { Location = 3, Binding = 0, Format = Format.R32G32B32A32Sfloat, Offset = (uint)Marshal.OffsetOf<TextCurveVertex>(nameof(TextCurveVertex.Color)) }
        };

        // For 3D floating text, depth testing is enabled, but depth writing is disabled so transparent text won't block objects behind it
        builder.BuildPipeline(vertShader, fragShader, colorFormat, binding, attributes, depthFormat, depthWrite: false, enableAlphaBlending: true);
        return builder;
    }
}
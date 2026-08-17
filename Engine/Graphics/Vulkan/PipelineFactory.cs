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

        // Layout for TextCurveVertex: Vector2 Position (8), Vector2 UV (8), Vector4 Color (16) = 32 bytes
        var binding = new VertexInputBindingDescription
        {
            Binding = 0,
            Stride = 32,
            InputRate = VertexInputRate.Vertex
        };

        Span<VertexInputAttributeDescription> attributes = stackalloc VertexInputAttributeDescription[]
        {
            new VertexInputAttributeDescription { Binding = 0, Location = 0, Format = Format.R32G32Sfloat, Offset = 0 },       // Position
            new VertexInputAttributeDescription { Binding = 0, Location = 1, Format = Format.R32G32Sfloat, Offset = 8 },       // Curve UV
            new VertexInputAttributeDescription { Binding = 0, Location = 2, Format = Format.R32G32B32A32Sfloat, Offset = 16 } // Color
        };

        // For 3D floating text, depth testing is enabled, but depth writing is disabled so transparent text won't block objects behind it
        builder.BuildPipeline(vertShader, fragShader, colorFormat, binding, attributes, depthFormat, depthWrite: false, enableAlphaBlending: true);
        return builder;
    }
}
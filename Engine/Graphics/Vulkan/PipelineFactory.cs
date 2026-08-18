using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics.Vulkan;

public static class PipelineFactory
{
    // Standard Forward Pipelines
    public static VulkanPipelineBuilder CreateStandard3DPipeline(
        Vk vk, Device device,
        byte[] vertShader, byte[] fragShader,
        Format colorFormat, Format depthFormat)
    {
        var builder = new VulkanPipelineBuilder(vk, device);

        var binding = new VertexInputBindingDescription
        {
            Binding = 0,
            Stride = 32,
            InputRate = VertexInputRate.Vertex
        };

        Span<VertexInputAttributeDescription> attributes = stackalloc VertexInputAttributeDescription[]
        {
            new VertexInputAttributeDescription { Binding = 0, Location = 0, Format = Format.R32G32B32Sfloat, Offset = 0 },
            new VertexInputAttributeDescription { Binding = 0, Location = 1, Format = Format.R32G32B32Sfloat, Offset = 12 },
            new VertexInputAttributeDescription { Binding = 0, Location = 2, Format = Format.R32G32Sfloat, Offset = 24 }
        };

        builder.BuildPipeline(
            vertShader,
            fragShader,
            new[] { colorFormat },
            binding,
            attributes,
            depthFormat: depthFormat,
            depthWrite: true
        );
        return builder;
    }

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

        builder.BuildPipeline(
            vertShader,
            fragShader,
            new[] { colorFormat },
            binding,
            attributes,
            depthFormat: depthFormat,
            depthWrite: false,
            enableAlphaBlending: true
        );
        return builder;
    }

    // Deferred G-Buffer Geometry Pipeline
    public static VulkanPipelineBuilder CreateGBufferPipeline(
        Vk vk, Device device,
        byte[] vertBytes, byte[] fragBytes,
        Format depthFormat,
        ReadOnlySpan<DescriptorSetLayout> descriptorSetLayouts = default)
    {
        var builder = new VulkanPipelineBuilder(vk, device);

        Format[] gBufferFormats = new[]
        {
            Format.R16G16B16A16Sfloat, // 0: Position
            Format.R16G16B16A16Sfloat, // 1: Normal
            Format.R8G8B8A8Unorm,     // 2: Albedo
            Format.R8G8B8A8Unorm      // 3: PBR Params
        };

        var bindingDesc = new VertexInputBindingDescription
        {
            Binding = 0,
            Stride = 32, // Match mesh stride
            InputRate = VertexInputRate.Vertex
        };

        var attributeDescs = new VertexInputAttributeDescription[]
        {
            new(0, 0, Format.R32G32B32Sfloat, 0),  // Position
            new(1, 0, Format.R32G32B32Sfloat, 12), // Normal
            new(2, 0, Format.R32G32Sfloat, 24)    // UV
        };

        builder.BuildPipeline(
            vertShaderCode: vertBytes,
            fragShaderCode: fragBytes,
            colorAttachmentFormats: gBufferFormats,
            bindingDescription: bindingDesc,
            attributeDescriptions: attributeDescs,
            descriptorSetLayouts: descriptorSetLayouts,
            depthFormat: depthFormat,
            depthWrite: true,
            enableAlphaBlending: false,
            cullMode: CullModeFlags.BackBit
        );

        return builder;
    }

    // Deferred Lighting Fullscreen Pass Pipeline
    public static VulkanPipelineBuilder CreateDeferredLightingPipeline(
        Vk vk, Device device,
        byte[] vertBytes, byte[] fragBytes,
        Format swapchainFormat,
        ReadOnlySpan<DescriptorSetLayout> descriptorSetLayouts = default)
    {
        var builder = new VulkanPipelineBuilder(vk, device);

        VertexInputBindingDescription emptyBinding = default;
        Span<VertexInputAttributeDescription> emptyAttributes = stackalloc VertexInputAttributeDescription[0];

        builder.BuildPipeline(
            vertShaderCode: vertBytes,
            fragShaderCode: fragBytes,
            colorAttachmentFormats: new[] { swapchainFormat },
            bindingDescription: emptyBinding,
            attributeDescriptions: emptyAttributes,
            descriptorSetLayouts: descriptorSetLayouts,
            depthFormat: Format.Undefined,
            depthWrite: false,
            enableAlphaBlending: false,
            cullMode: CullModeFlags.None
        );

        return builder;
    }
}
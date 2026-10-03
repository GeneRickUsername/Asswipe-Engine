using Asswipe.Engine.Graphics.Buffers;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Engine.Graphics.Vulkan;

public static class FoxPipelineFactory
{
    // =========================================================================
    // DESCRIPTOR SET LAYOUT CREATORS
    // =========================================================================

    /// <summary>
    /// Set 1 (GBuffer Skinning Pass): Bone Matrices Texture Sampler
    /// </summary>
    public static unsafe DescriptorSetLayout CreateSkinningDescriptorSetLayout(Vk vk, Device device)
    {
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[2];

        bindings[0] = new()
        {
            Binding = 0,
            DescriptorType = DescriptorType.StorageBuffer,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.VertexBit // Or VertexBit | ComputeBit depending on usage
        };

        bindings[1] = new()
        {
            Binding = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.VertexBit // Or VertexBit | ComputeBit depending on usage
        };

        DescriptorSetLayoutCreateInfo createInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 2,
            PBindings = bindings
        };

        if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
            throw new Exception("[FoxPipelineFactory] Failed to create Skinning/Instance SSBO SetLayout.");

        return layout;
    }

    /// <summary>
    /// Set 0 (Deferred Lighting Pass): G-Buffer Samplers + SSBOs + Light Buffers
    /// </summary>
    public static unsafe DescriptorSetLayout CreateDeferredLightingDescriptorSetLayout(Vk vk, Device device)
    {
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[7];

        // 0: RT0 (Albedo + Decal Mask)
        bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 1: RT1 (Normals + Cubemap Mask)
        bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 2: RT2 (Roughness, Opacity, Material ID, Specular Intensity)
        bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 3: Depth Target
        bindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 4: Light Probes SSBO
        bindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 5: Lights SSBO
        bindings[5] = new DescriptorSetLayoutBinding { Binding = 5, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 6: Light Counts Uniform Buffer
        bindings[6] = new DescriptorSetLayoutBinding { Binding = 6, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };

        DescriptorSetLayoutCreateInfo createInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 7,
            PBindings = bindings
        };

        if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
            throw new Exception("[FoxPipelineFactory] Failed to create Deferred Lighting SetLayout.");

        return layout;
    }

    /// <summary>
    /// Set 1 (Deferred Lighting Pass): Raycast
    /// </summary>
    public static unsafe DescriptorSetLayout CreateShadowMapDescriptorSetLayout(Vk vk, Device device)
    {
        DescriptorSetLayoutBinding binding = new()
        {
            Binding = 0,
            DescriptorType = DescriptorType.AccelerationStructureKhr,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.FragmentBit | ShaderStageFlags.RaygenBitKhr
        };

        DescriptorSetLayoutCreateInfo createInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 1,
            PBindings = &binding
        };

        if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
            throw new Exception("Failed to create Shadow Map / Acceleration Structure descriptor layout.");

        return layout;
    }

    /// <summary>
    /// Set 0 (GBuffer Base Pass): Material Textures (Albedo, Normal, Bayer Dither Matrix)
    /// </summary>
    public static unsafe DescriptorSetLayout CreateGBufferMaterialDescriptorSetLayout(Vk vk, Device device)
    {
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[3];

        // 0: Diffuse / Albedo Map
        bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 1: Normal Map
        bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 2: 8x8 Bayer Matrix Dither Texture
        bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };

        DescriptorSetLayoutCreateInfo createInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 3,
            PBindings = bindings
        };

        if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
            throw new Exception("[FoxPipelineFactory] Failed to create Material SetLayout.");

        return layout;
    }

    public static unsafe DescriptorSetLayout CreateEmptyDescriptorSetLayout(Vk vk, Device device)
    {
        DescriptorSetLayoutCreateInfo createInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 0,
            PBindings = null
        };

        if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
            throw new Exception("[FoxPipelineFactory] Failed to create empty SetLayout.");

        return layout;
    }

    /// <summary>
    /// Set 0 (Compute Pass): Standard layout for 1 Storage Buffer (SSBO) and 2 Storage Images.
    /// </summary>
    public static unsafe DescriptorSetLayout CreateComputeDescriptorSetLayout(Vk vk, Device device)
    {
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[3];

        // 0: Input/Output SSBO (e.g., Tectonic Points / Grid Data)
        bindings[0] = new DescriptorSetLayoutBinding
        {
            Binding = 0,
            DescriptorType = DescriptorType.StorageBuffer,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.ComputeBit
        };

        // 1: Output Storage Image (e.g., Raw Heightmap)
        bindings[1] = new DescriptorSetLayoutBinding
        {
            Binding = 1,
            DescriptorType = DescriptorType.StorageImage,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.ComputeBit
        };

        // 2: Output Storage Image (e.g., Eroded/Filtered Heightmap)
        bindings[2] = new DescriptorSetLayoutBinding
        {
            Binding = 2,
            DescriptorType = DescriptorType.StorageImage,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.ComputeBit
        };

        DescriptorSetLayoutCreateInfo createInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 3,
            PBindings = bindings
        };

        if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
            throw new Exception("[FoxPipelineFactory] Failed to create Compute DescriptorSetLayout.");

        return layout;
    }

    // =========================================================================
    // PIPELINE CREATION METHODS
    // =========================================================================

    public static VulkanPipelineBuilder CreateStandard3DPipeline(
        Vk vk, Device device, byte[] vertSpirv, byte[] fragSpirv, Format colorFormat, Format depthFormat, DescriptorSetLayout[]? layouts = null)
    {
        var builder = new VulkanPipelineBuilder(vk, device)
            .SetShaderStages(vertSpirv, fragSpirv)
            .SetVertexInputDescription(Vertex.GetBindingDescription(), Vertex.GetAttributeDescriptions())
            .SetInputTopology(PrimitiveTopology.TriangleList)
            .SetPolygonMode(PolygonMode.Fill)
            .SetCullMode(CullModeFlags.BackBit, FrontFace.CounterClockwise)
            .SetDepthTest(depthTest: true, depthWrite: true, CompareOp.Less)
            .SetColorBlending(blendEnable: false)
            .SetDynamicRenderingFormats(new[] { colorFormat }, depthFormat)
            .AddPushConstantRange(ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, 128);

        if (layouts != null)
        {
            foreach (var layout in layouts)
            {
                builder.AddDescriptorSetLayout(layout);
            }
        }

        return builder.Build();
    }

    public static VulkanPipelineBuilder Create3DTextPipeline(
        Vk vk, Device device, byte[] vertSpirv, byte[] fragSpirv, Format depthFormat, Format[] gBufferFormats, DescriptorSetLayout[]? layouts = null)
    {
        var builder = new VulkanPipelineBuilder(vk, device)
            .SetShaderStages(vertSpirv, fragSpirv)
            .SetVertexInputDescription(Vertex.GetBindingDescription(), Vertex.GetAttributeDescriptions())
            .SetInputTopology(PrimitiveTopology.TriangleList)
            .SetPolygonMode(PolygonMode.Fill)
            .SetCullMode(CullModeFlags.None, FrontFace.CounterClockwise)
            .SetDepthTest(depthTest: true, depthWrite: false, CompareOp.LessOrEqual)
            .SetMultiColorBlending(gBufferFormats.Length, blendEnable: true)
            .SetDynamicRenderingFormats(gBufferFormats, depthFormat)
            .AddPushConstantRange(ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, 128);

        if (layouts != null)
        {
            foreach (var layout in layouts)
            {
                builder.AddDescriptorSetLayout(layout);
            }
        }

        return builder.Build();
    }

    public unsafe static VulkanPipelineBuilder CreateGBufferPipeline(
        Vk vk, Device device, byte[] vertSpirv, byte[] fragSpirv, Format depthFormat, Format[] gBufferFormats, DescriptorSetLayout[] layouts)
    {
        var builder = new VulkanPipelineBuilder(vk, device)
            .SetShaderStages(vertSpirv, fragSpirv)
            .SetVertexInputDescription(Vertex.GetBindingDescription(), Vertex.GetAttributeDescriptions())
            .SetInputTopology(PrimitiveTopology.TriangleList)
            .SetPolygonMode(PolygonMode.Fill)
            .SetCullMode(CullModeFlags.BackBit, FrontFace.CounterClockwise)
            .SetDepthTest(depthTest: true, depthWrite: true, CompareOp.Less)
            .SetMultiColorBlending(gBufferFormats.Length, blendEnable: false)
            .SetDynamicRenderingFormats(gBufferFormats, depthFormat)
            .AddPushConstantRange(ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, 64);

        foreach (var layout in layouts)
        {
            builder.AddDescriptorSetLayout(layout);
        }

        return builder.Build();
    }

    public static VulkanPipelineBuilder CreateStencilLightVolumePipeline(
        Vk vk, Device device, byte[] vertSpirv, Format depthFormat, DescriptorSetLayout[] layouts)
    {
        StencilOpState frontStencil = new()
        {
            FailOp = StencilOp.Keep,
            PassOp = StencilOp.DecrementAndWrap,
            DepthFailOp = StencilOp.Keep,
            CompareOp = CompareOp.Always,
            CompareMask = 0xFF,
            WriteMask = 0xFF,
            Reference = 0
        };

        StencilOpState backStencil = new()
        {
            FailOp = StencilOp.Keep,
            PassOp = StencilOp.IncrementAndWrap,
            DepthFailOp = StencilOp.Keep,
            CompareOp = CompareOp.Always,
            CompareMask = 0xFF,
            WriteMask = 0xFF,
            Reference = 0
        };

        var builder = new VulkanPipelineBuilder(vk, device)
            .SetShaderStages(vertSpirv, null)
            .SetVertexInputDescription(Vertex.GetBindingDescription(), Vertex.GetAttributeDescriptions())
            .SetInputTopology(PrimitiveTopology.TriangleList)
            .SetPolygonMode(PolygonMode.Fill)
            .SetCullMode(CullModeFlags.None, FrontFace.CounterClockwise)
            .SetDepthTest(depthTest: true, depthWrite: false, CompareOp.Less)
            .SetStencilTest(stencilTest: true, frontStencil, backStencil)
            .SetDynamicRenderingFormats(Array.Empty<Format>(), depthFormat);

        foreach (var layout in layouts)
        {
            builder.AddDescriptorSetLayout(layout);
        }

        return builder.Build();
    }

    public unsafe static VulkanPipelineBuilder CreateDeferredLightingPipeline(
         Vk vk, Device device, byte[] vertSpirv, byte[] fragSpirv, Format colorFormat, DescriptorSetLayout[]? layouts = null)
    {
        var builder = new VulkanPipelineBuilder(vk, device)
            .SetShaderStages(vertSpirv, fragSpirv)
            .SetEmptyVertexInput()
            .SetInputTopology(PrimitiveTopology.TriangleList)
            .SetPolygonMode(PolygonMode.Fill)
            .SetCullMode(CullModeFlags.None, FrontFace.CounterClockwise)
            .SetDepthTest(depthTest: false, depthWrite: false, CompareOp.Always)
            .SetAdditiveBlending()
            .SetDynamicRenderingFormats(new[] { colorFormat }, Format.Undefined)
            .AddPushConstantRange(ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(DeferredLightingPushConstants));

        if (layouts != null)
        {
            foreach (var layout in layouts)
            {
                builder.AddDescriptorSetLayout(layout);
            }
        }

        return builder.Build();
    }

    public unsafe static VulkanPipelineBuilder CreateShadowPipeline(
        Vk vk, Device device, byte[] vertSpirv, byte[]? fragSpirv, Format depthFormat, DescriptorSetLayout[]? layouts = null)
    {
        var builder = new VulkanPipelineBuilder(vk, device)
            .SetShaderStages(vertSpirv, fragSpirv)
            .SetVertexInputDescription(Vertex.GetBindingDescription(), Vertex.GetAttributeDescriptions())
            .SetInputTopology(PrimitiveTopology.TriangleList)
            .SetPolygonMode(PolygonMode.Fill)
            .SetCullMode(CullModeFlags.FrontBit, FrontFace.CounterClockwise)
            .SetDepthTest(depthTest: true, depthWrite: true, CompareOp.LessOrEqual)
            .SetDynamicRenderingFormats(Array.Empty<Format>(), depthFormat)
            .AddPushConstantRange(ShaderStageFlags.VertexBit, 0, (uint)sizeof(ShadowPushConstants));

        if (layouts != null)
        {
            foreach (var layout in layouts)
            {
                builder.AddDescriptorSetLayout(layout);
            }
        }

        return builder.Build();
    }

    public static unsafe VulkanPipelineBuilder CreateSplashTextPipeline(
    Vk vk,
    Device device,
    byte[] vertShaderCode,
    byte[] fragShaderCode,
    Format colorFormat,
    DescriptorSetLayout[] setLayouts)
    {
        VertexInputBindingDescription bindingDescription = new()
        {
            Binding = 0,
            Stride = (uint)sizeof(VulkanSplashFontRenderer.TextVertex),
            InputRate = VertexInputRate.Vertex
        };

        VertexInputAttributeDescription[] attributeDescriptions = new VertexInputAttributeDescription[]
        {
        new() { Binding = 0, Location = 0, Format = Format.R32G32Sfloat, Offset = 0 },
        new() { Binding = 0, Location = 1, Format = Format.R32G32Sfloat, Offset = sizeof(float) * 2 },
        new() { Binding = 0, Location = 2, Format = Format.R32G32B32A32Sfloat, Offset = sizeof(float) * 4 }
        };

        var builder = new VulkanPipelineBuilder(vk, device)
            .SetShaderStages(vertShaderCode, fragShaderCode)
            .SetVertexInputDescription(bindingDescription, attributeDescriptions)
            .SetInputTopology(PrimitiveTopology.TriangleList)
            .SetPolygonMode(PolygonMode.Fill)
            .SetCullMode(CullModeFlags.None, FrontFace.CounterClockwise)
            .SetDepthTest(depthTest: false, depthWrite: false, CompareOp.Always)
            .SetColorBlending(blendEnable: true)
            .SetDynamicRenderingFormats(new[] { colorFormat }, Format.Undefined);

        if (setLayouts != null)
        {
            foreach (var layout in setLayouts)
            {
                builder.AddDescriptorSetLayout(layout);
            }
        }

        return builder.Build();
    }

    /// <summary>
    /// Compiles a SPIR-V compute shader into a Vulkan Compute Pipeline.
    /// </summary>
    public static unsafe Pipeline CreateComputePipeline(
        Vk vk,
        Device device,
        PipelineLayout pipelineLayout,
        byte[] computeShaderSpirv)
    {
        fixed (byte* codePtr = computeShaderSpirv)
        {
            ShaderModuleCreateInfo moduleCreateInfo = new()
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)computeShaderSpirv.Length,
                PCode = (uint*)codePtr
            };

            if (vk.CreateShaderModule(device, &moduleCreateInfo, null, out var shaderModule) != Result.Success)
                throw new Exception("[FoxPipelineFactory] Failed to create compute shader module.");

            try
            {
                // Convert entry point string to byte pointer
                byte* mainSymbol = (byte*)SilkMarshal.StringToMemory("main");

                ComputePipelineCreateInfo pipelineCreateInfo = new()
                {
                    SType = StructureType.ComputePipelineCreateInfo,
                    Stage = new PipelineShaderStageCreateInfo
                    {
                        SType = StructureType.PipelineShaderStageCreateInfo,
                        Stage = ShaderStageFlags.ComputeBit,
                        Module = shaderModule,
                        PName = mainSymbol
                    },
                    Layout = pipelineLayout
                };

                Pipeline pipeline;
                Result result = vk.CreateComputePipelines(
                    device,
                    default, // PipelineCache
                    1,
                    &pipelineCreateInfo,
                    null,
                    &pipeline
                );

                SilkMarshal.Free((nint)mainSymbol);

                if (result != Result.Success)
                    throw new Exception($"[FoxPipelineFactory] Failed to create compute pipeline. Result: {result}");

                return pipeline;
            }
            finally
            {
                vk.DestroyShaderModule(device, shaderModule, null);
            }
        }
    }

    public static bool HasStencilComponent(Format format)
    {
        return format == Format.D32SfloatS8Uint ||
               format == Format.D24UnormS8Uint ||
               format == Format.D16UnormS8Uint;
    }

    public static ImageAspectFlags GetDepthAspectFlags(Format depthFormat)
    {
        ImageAspectFlags flags = ImageAspectFlags.DepthBit;
        if (HasStencilComponent(depthFormat))
        {
            flags |= ImageAspectFlags.StencilBit;
        }
        return flags;
    }
}
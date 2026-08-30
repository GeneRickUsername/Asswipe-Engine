using Asswipe.Engine.Graphics.Buffers;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics.Vulkan;

public static class FoxPipelineFactory
{
    // =========================================================================
    // DESCRIPTOR SET LAYOUT CREATORS
    // =========================================================================

    /// <summary>
    /// Set 0: G-Buffer Samplers + Shadow Map + Dynamic Light SSBO + Material LUT
    /// </summary>
    public static unsafe DescriptorSetLayout CreateDeferredLightingDescriptorSetLayout(Vk vk, Device device)
    {
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[8];

        // 0: RT0 (Albedo + Decal Mask)
        bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 1: RT1 (Normals + Cubemap Mask)
        bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 2: RT2 (Roughness, Opacity, Material ID, Specular Intensity)
        bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 3: Native Depth
        bindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 4: Light Probes
        bindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 5: Lights
         bindings[5] = new DescriptorSetLayoutBinding { Binding = 5, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 6: Light Counts
        bindings[6] = new DescriptorSetLayoutBinding { Binding = 6, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 7: Shadow Map
        bindings[7] = new DescriptorSetLayoutBinding { Binding = 7, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        
        DescriptorSetLayoutCreateInfo createInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 8,
            PBindings = bindings
        };

        if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
            throw new Exception("[FoxPipelineFactory] Failed to create Deferred SetLayout.");

        return layout;
    }

    /// <summary>
    /// Set 2: Shadow Map
    /// </summary>
    public static unsafe DescriptorSetLayout CreateShadowMapDescriptorSetLayout(Vk vk, Device device)
    {
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[2];

        // Set 1 Bindings
        bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }; // 2D Shadow Map
        bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }; // Cube Shadow Map

        DescriptorSetLayoutCreateInfo createInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 2,
            PBindings = bindings
        };

        if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
            throw new Exception("[FoxPipelineFactory] Failed to create Shadow SetLayout.");

        return layout;
    }

    /// <summary>
    /// Set 1: G-Buffer Base Pass Textures (Bayer Matrix, Material Textures)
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

    // =========================================================================
    // PIPELINE CREATION METHODS
    // =========================================================================

    /// <summary>
    /// Standard Forward 3D Pass (Solid Opaque Meshes, Single Target)
    /// </summary>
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

    /// <summary>
    /// 3D Text / UI Pass (Alpha Blended Transparency - G-Buffer Compatible)
    /// </summary>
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

    /// <summary>
    /// Fox Engine G-Buffer Base Pass Pipeline (3 Offscreen Color Attachments: RT0, RT1, RT2)
    /// </summary>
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
            .AddPushConstantRange(ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, 128);

        foreach (var layout in layouts)
        {
            builder.AddDescriptorSetLayout(layout);
        }

        return builder.Build();
    }

    /// <summary>
    /// Fox Engine Stencil Light Volume Pass (Masks pixels intersecting light bounding spheres/cones)
    /// </summary>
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

    /// <summary>
    /// Fox Engine Deferred Lighting Resolve Pass (Processes G-Buffer + Light Data -> Swapchain)
    /// Supports L2 SH Probes (9 Vector4s) via Push Constants (320 Bytes total)
    /// </summary>
    public static VulkanPipelineBuilder CreateDeferredLightingPipeline(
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
            // Kept at 128 bytes to comply with all Vulkan hardware implementation limits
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
using Asswipe.Client.Graphics.Buffers;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Client.Graphics.Vulkan;

public static class FoxPipelineFactory
{
    // =========================================================================
    // DESCRIPTOR SET LAYOUT HELPERS & CREATORS
    // =========================================================================

    public static unsafe DescriptorSetLayout CreateDescriptorSetLayout(Vk vk, Device device, params DescriptorSetLayoutBinding[] bindings)
    {
        fixed (DescriptorSetLayoutBinding* pBindings = bindings)
        {
            DescriptorSetLayoutCreateInfo createInfo = new()
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = (uint)bindings.Length,
                PBindings = pBindings
            };

            if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
                throw new Exception("[FoxPipelineFactory] Failed to create DescriptorSetLayout.");

            return layout;
        }
    }

    public static DescriptorSetLayoutBinding Binding(uint binding, DescriptorType type, ShaderStageFlags stages, uint count = 1)
        => new() { Binding = binding, DescriptorType = type, DescriptorCount = count, StageFlags = stages };

    // Layout Shortcuts
    public static DescriptorSetLayout CreateEmptyDescriptorSetLayout(Vk vk, Device device)
        => CreateDescriptorSetLayout(vk, device);

    public static DescriptorSetLayout CreateSkinningDescriptorSetLayout(Vk vk, Device device)
        => CreateDescriptorSetLayout(vk, device,
            Binding(0, DescriptorType.StorageBuffer, ShaderStageFlags.VertexBit),
            Binding(1, DescriptorType.StorageBuffer, ShaderStageFlags.VertexBit));

    public static DescriptorSetLayout CreateGBufferMaterialDescriptorSetLayout(Vk vk, Device device)
        => CreateDescriptorSetLayout(vk, device,
            Binding(0, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
            Binding(1, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
            Binding(2, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit));

    /// <summary>
    /// G-buffer set 2: per-instance material slots, the two texture arrays the shader resolves surfaces from, and the
    /// per-body damage texture array (BodyDamageTextures).
    /// Must match Assets/Prototypes/DescriptorSets/surfaceMaterial.yml (the pipeline is built from that one).
    /// </summary>
    public static DescriptorSetLayout CreateSurfaceMaterialDescriptorSetLayout(Vk vk, Device device)
        => CreateDescriptorSetLayout(vk, device,
            Binding(0, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),
            Binding(1, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
            Binding(2, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
            Binding(3, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit));

    public static DescriptorSetLayout CreateShadowMapDescriptorSetLayout(Vk vk, Device device)
        => CreateDescriptorSetLayout(vk, device,
            Binding(0, DescriptorType.AccelerationStructureKhr, ShaderStageFlags.FragmentBit | ShaderStageFlags.RaygenBitKhr));

    public static DescriptorSetLayout CreateComputeDescriptorSetLayout(Vk vk, Device device)
        => CreateDescriptorSetLayout(vk, device,
            Binding(0, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            Binding(1, DescriptorType.StorageImage, ShaderStageFlags.ComputeBit),
            Binding(2, DescriptorType.StorageImage, ShaderStageFlags.ComputeBit));

    public static DescriptorSetLayout CreateDeferredLightingDescriptorSetLayout(Vk vk, Device device)
        => CreateDescriptorSetLayout(vk, device,
            Binding(0, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
            Binding(1, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
            Binding(2, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
            Binding(3, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
            Binding(4, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),
            Binding(5, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),
            Binding(6, DescriptorType.UniformBuffer, ShaderStageFlags.FragmentBit),
            Binding(7, DescriptorType.UniformBuffer, ShaderStageFlags.FragmentBit),  // surface lighting LUT
            Binding(8, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),  // light clusters (LightClusterGrid)
            Binding(9, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),  // which chunks of light probes there are
            Binding(10, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit), // the spaces they are in
            Binding(11, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit), // atmosphere parameters (AtmospherePass)
            Binding(12, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit), // atmosphere transmittance
            Binding(13, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),  // sky view
            Binding(14, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),  // how far each chunk of light probes is shown yet (BounceLightPass)
            Binding(15, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit), // what a ray has hit (SceneHitTable)
            Binding(16, DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit), // wormholes near the camera (MouthTable)
            Binding(17, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit), // planet SPOM albedo+roughness map
            Binding(18, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit), // planet SPOM height+water+slope map
            Binding(19, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit)); // half-res RT sun shadow mask

    // =========================================================================
    // PIPELINE CREATION BUILDER WRAPPER
    // =========================================================================

    public record struct PipelineConfig(
        CullModeFlags CullMode = CullModeFlags.BackBit,
        bool DepthTest = true,
        bool DepthWrite = true,
        CompareOp DepthOp = CompareOp.Less,
        bool BlendEnable = false,
        bool AdditiveBlend = false,
        uint PushConstantSize = 128,
        ShaderStageFlags PushStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
        ColorComponentFlags[]? ColorWriteMasks = null
    );

    /// <summary>Parses a write mask such as "RGB", "RGBA" or "None" (empty or null: RGBA).</summary>
    public static ColorComponentFlags ParseColorWriteMask(string? mask)
    {
        if (string.IsNullOrWhiteSpace(mask)) return ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit;
        if (mask.Trim().Equals("None", StringComparison.OrdinalIgnoreCase)) return 0;
        ColorComponentFlags flags = 0;
        foreach (char c in mask.ToUpperInvariant())
        {
            flags |= c switch
            {
                'R' => ColorComponentFlags.RBit,
                'G' => ColorComponentFlags.GBit,
                'B' => ColorComponentFlags.BBit,
                'A' => ColorComponentFlags.ABit,
                _ => 0
            };
        }
        return flags;
    }

    public static VulkanPipelineBuilder BuildGraphicsPipeline(
        Vk vk, Device device, byte[] vertSpirv, byte[]? fragSpirv,
        Format[] colorFormats, Format depthFormat,
        PipelineConfig config, DescriptorSetLayout[]? layouts = null,
        VertexInputBindingDescription? binding = null, VertexInputAttributeDescription[]? attribs = null,
        PipelineCache cache = default)
    {
        var builder = new VulkanPipelineBuilder(vk, device)
            .SetShaderStages(vertSpirv, fragSpirv)
            .SetInputTopology(PrimitiveTopology.TriangleList)
            .SetPolygonMode(PolygonMode.Fill)
            .SetCullMode(config.CullMode, FrontFace.CounterClockwise)
            .SetDepthTest(config.DepthTest, config.DepthWrite, config.DepthOp)
            .SetDynamicRenderingFormats(colorFormats, depthFormat);

        if (binding.HasValue && attribs != null)
            builder.SetVertexInputDescription(binding.Value, attribs);
        else
            builder.SetEmptyVertexInput();

        if (config.AdditiveBlend)
            builder.SetAdditiveBlending();
        else if (colorFormats.Length > 1)
            builder.SetMultiColorBlending(colorFormats.Length, config.BlendEnable);
        else
            builder.SetColorBlending(config.BlendEnable);

        if (config.ColorWriteMasks != null)
            builder.SetColorWriteMasks(config.ColorWriteMasks);

        if (config.PushConstantSize > 0)
            builder.AddPushConstantRange(config.PushStages, 0, config.PushConstantSize);

        if (layouts != null)
            foreach (var layout in layouts) builder.AddDescriptorSetLayout(layout);

        return builder.Build(cache);
    }

    // Standard Preset Pass Wrappers
    public static VulkanPipelineBuilder CreateStandard3DPipeline(Vk vk, Device device, byte[] vert, byte[] frag, Format colorFormat, Format depthFormat, DescriptorSetLayout[]? layouts = null)
        => BuildGraphicsPipeline(vk, device, vert, frag, new[] { colorFormat }, depthFormat, new(), layouts, Vertex.GetBindingDescription(), Vertex.GetAttributeDescriptions());

    public static VulkanPipelineBuilder CreateGBufferPipeline(Vk vk, Device device, byte[] vert, byte[] frag, Format depthFormat, Format[] gBufferFormats, DescriptorSetLayout[] layouts)
        => BuildGraphicsPipeline(vk, device, vert, frag, gBufferFormats, depthFormat, new(DepthOp: CompareOp.Greater, PushConstantSize: 64), layouts, Vertex.GetBindingDescription(), Vertex.GetAttributeDescriptions()); // reversed Z

    public static VulkanPipelineBuilder Create3DTextPipeline(Vk vk, Device device, byte[] vert, byte[] frag, Format depthFormat, Format[] gBufferFormats, DescriptorSetLayout[]? layouts = null)
        => BuildGraphicsPipeline(vk, device, vert, frag, gBufferFormats, depthFormat, new(CullModeFlags.None, DepthWrite: false, DepthOp: CompareOp.GreaterOrEqual, BlendEnable: true), layouts, Vertex.GetBindingDescription(), Vertex.GetAttributeDescriptions()); // reversed Z

    public unsafe static VulkanPipelineBuilder CreateDeferredLightingPipeline(Vk vk, Device device, byte[] vert, byte[] frag, Format colorFormat, DescriptorSetLayout[]? layouts = null)
        => BuildGraphicsPipeline(vk, device, vert, frag, new[] { colorFormat }, Format.Undefined, new(CullModeFlags.None, DepthTest: false, DepthWrite: false, DepthOp: CompareOp.Always, AdditiveBlend: true, PushConstantSize: (uint)sizeof(DeferredLightingPushConstants)), layouts);

    public unsafe static VulkanPipelineBuilder CreateShadowPipeline(Vk vk, Device device, byte[] vert, byte[]? frag, Format depthFormat, DescriptorSetLayout[]? layouts = null)
        => BuildGraphicsPipeline(vk, device, vert, frag, Array.Empty<Format>(), depthFormat, new(CullModeFlags.FrontBit, DepthOp: CompareOp.LessOrEqual, PushConstantSize: (uint)sizeof(ShadowPushConstants), PushStages: ShaderStageFlags.VertexBit), layouts, Vertex.GetBindingDescription(), Vertex.GetAttributeDescriptions());

    public unsafe static VulkanPipelineBuilder CreateSplashTextPipeline(Vk vk, Device device, byte[] vert, byte[] frag, Format colorFormat, DescriptorSetLayout[] setLayouts)
    {
        VertexInputBindingDescription binding = new() { Binding = 0, Stride = (uint)sizeof(VulkanSplashFontRenderer.TextVertex), InputRate = VertexInputRate.Vertex };
        VertexInputAttributeDescription[] attribs = {
            new() { Binding = 0, Location = 0, Format = Format.R32G32Sfloat, Offset = 0 },
            new() { Binding = 0, Location = 1, Format = Format.R32G32Sfloat, Offset = sizeof(float) * 2 },
            new() { Binding = 0, Location = 2, Format = Format.R32G32B32A32Sfloat, Offset = sizeof(float) * 4 }
        };
        return BuildGraphicsPipeline(vk, device, vert, frag, new[] { colorFormat }, Format.Undefined, new(CullModeFlags.None, DepthTest: false, DepthWrite: false, DepthOp: CompareOp.Always, BlendEnable: true, PushConstantSize: 0), setLayouts, binding, attribs);
    }

    public static VulkanPipelineBuilder CreateStencilLightVolumePipeline(Vk vk, Device device, byte[] vert, Format depthFormat, DescriptorSetLayout[] layouts)
    {
        StencilOpState front = new() { FailOp = StencilOp.Keep, PassOp = StencilOp.DecrementAndWrap, DepthFailOp = StencilOp.Keep, CompareOp = CompareOp.Always, CompareMask = 0xFF, WriteMask = 0xFF };
        StencilOpState back = new() { FailOp = StencilOp.Keep, PassOp = StencilOp.IncrementAndWrap, DepthFailOp = StencilOp.Keep, CompareOp = CompareOp.Always, CompareMask = 0xFF, WriteMask = 0xFF };

        var builder = BuildGraphicsPipeline(vk, device, vert, null, Array.Empty<Format>(), depthFormat, new(CullModeFlags.None, DepthWrite: false, PushConstantSize: 0), layouts, Vertex.GetBindingDescription(), Vertex.GetAttributeDescriptions());
        return builder.SetStencilTest(stencilTest: true, front, back);
    }

    // =========================================================================
    // COMPUTE PIPELINE CREATION
    // =========================================================================

    public static unsafe Pipeline CreateComputePipeline(Vk vk, Device device, PipelineLayout pipelineLayout, byte[] computeShaderSpirv, PipelineCache cache = default)
    {
        fixed (byte* codePtr = computeShaderSpirv)
        {
            ShaderModuleCreateInfo moduleCreateInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)computeShaderSpirv.Length, PCode = (uint*)codePtr };
            if (vk.CreateShaderModule(device, &moduleCreateInfo, null, out var shaderModule) != Result.Success)
                throw new Exception("[FoxPipelineFactory] Failed to create compute shader module.");

            try
            {
                byte* mainSymbol = (byte*)SilkMarshal.StringToMemory("main");
                ComputePipelineCreateInfo pipelineCreateInfo = new()
                {
                    SType = StructureType.ComputePipelineCreateInfo,
                    Stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = shaderModule, PName = mainSymbol },
                    Layout = pipelineLayout
                };

                Pipeline pipeline;
                Result result = vk.CreateComputePipelines(device, cache, 1, &pipelineCreateInfo, null, &pipeline);
                SilkMarshal.Free((nint)mainSymbol);

                if (result != Result.Success)
                    throw new Exception($"[FoxPipelineFactory] Failed to create compute pipeline: {result}");

                return pipeline;
            }
            finally { vk.DestroyShaderModule(device, shaderModule, null); }
        }
    }

    public static bool HasStencilComponent(Format format)
        => format == Format.D32SfloatS8Uint || format == Format.D24UnormS8Uint || format == Format.D16UnormS8Uint;

    public static ImageAspectFlags GetDepthAspectFlags(Format depthFormat)
        => ImageAspectFlags.DepthBit | (HasStencilComponent(depthFormat) ? ImageAspectFlags.StencilBit : 0);
}

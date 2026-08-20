using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Engine.Graphics.Vulkan;

public unsafe class VulkanPipelineBuilder
{
    private readonly Vk _vk;
    private readonly Device _device;

    private readonly List<PipelineShaderStageCreateInfo> _shaderStages = new();
    private readonly List<DescriptorSetLayout> _descriptorSetLayouts = new();
    private readonly List<nint> _allocatedStrings = new();
    private readonly List<PushConstantRange> _pushConstantRanges = new();

    private PipelineVertexInputStateCreateInfo _vertexInputInfo;
    private PipelineInputAssemblyStateCreateInfo _inputAssembly;
    private PipelineRasterizationStateCreateInfo _rasterizer;
    private PipelineDepthStencilStateCreateInfo _depthStencil;
    private PipelineMultisampleStateCreateInfo _multisampling;
    private PipelineColorBlendAttachmentState[] _colorBlendAttachments = Array.Empty<PipelineColorBlendAttachmentState>();
    private PipelineRenderingCreateInfo _pipelineRenderingInfo;

    public Pipeline Pipeline { get; private set; }
    public PipelineLayout PipelineLayout { get; private set; }

    public VulkanPipelineBuilder(Vk vk, Device device)
    {
        _vk = vk;
        _device = device;

        // Default Configurations
        SetInputTopology(PrimitiveTopology.TriangleList);
        SetPolygonMode(PolygonMode.Fill);
        SetCullMode(CullModeFlags.BackBit, FrontFace.CounterClockwise);
        SetDepthTest(depthTest: true, depthWrite: true, CompareOp.Less);

        _multisampling = new PipelineMultisampleStateCreateInfo
        {
            SType = StructureType.PipelineMultisampleStateCreateInfo,
            SampleShadingEnable = false,
            RasterizationSamples = SampleCountFlags.Count1Bit
        };
    }

    // =========================================================================
    // PIPELINE VALIDATION SAFEGUARD
    // =========================================================================

    /// <summary>
    /// Ensures that both the Pipeline and PipelineLayout handles are valid and non-zero.
    /// Throws an InvalidOperationException if either handle failed to build.
    /// </summary>
    public VulkanPipelineBuilder ThrowIfInvalidPipeline()
    {
        if (PipelineLayout.Handle == 0)
        {
            throw new InvalidOperationException("[VulkanPipelineBuilder] PipelineLayout handle is VK_NULL_HANDLE (0x0). Layout creation failed.");
        }

        if (Pipeline.Handle == 0)
        {
            throw new InvalidOperationException("[VulkanPipelineBuilder] Graphics Pipeline handle is VK_NULL_HANDLE (0x0). Pipeline compilation failed.");
        }

        return this;
    }

    // =========================================================================
    // SHADER & VERTEX INPUT STAGES
    // =========================================================================

    public VulkanPipelineBuilder SetShaderStages(byte[] vertSpirv, byte[]? fragSpirv)
    {
        if (vertSpirv != null && vertSpirv.Length > 0)
            _shaderStages.Add(CreateShaderStage(vertSpirv, ShaderStageFlags.VertexBit));

        if (fragSpirv != null && fragSpirv.Length > 0)
            _shaderStages.Add(CreateShaderStage(fragSpirv, ShaderStageFlags.FragmentBit));

        return this;
    }

    public VulkanPipelineBuilder SetVertexInputDescription(
        VertexInputBindingDescription bindingDescription,
        VertexInputAttributeDescription[] attributeDescriptions)
    {
        var pBinding = (VertexInputBindingDescription*)NativeMemory.Alloc((nuint)sizeof(VertexInputBindingDescription));
        *pBinding = bindingDescription;

        var pAttributes = (VertexInputAttributeDescription*)NativeMemory.Alloc((nuint)(sizeof(VertexInputAttributeDescription) * attributeDescriptions.Length));
        fixed (VertexInputAttributeDescription* pAttrSource = attributeDescriptions)
        {
            Unsafe.CopyBlock(pAttributes, pAttrSource, (uint)(sizeof(VertexInputAttributeDescription) * attributeDescriptions.Length));
        }

        _vertexInputInfo = new PipelineVertexInputStateCreateInfo
        {
            SType = StructureType.PipelineVertexInputStateCreateInfo,
            VertexBindingDescriptionCount = 1,
            PVertexBindingDescriptions = pBinding,
            VertexAttributeDescriptionCount = (uint)attributeDescriptions.Length,
            PVertexAttributeDescriptions = pAttributes
        };

        return this;
    }

    public VulkanPipelineBuilder SetEmptyVertexInput()
    {
        _vertexInputInfo = new PipelineVertexInputStateCreateInfo
        {
            SType = StructureType.PipelineVertexInputStateCreateInfo,
            VertexBindingDescriptionCount = 0,
            PVertexBindingDescriptions = null,
            VertexAttributeDescriptionCount = 0,
            PVertexAttributeDescriptions = null
        };

        return this;
    }

    // =========================================================================
    // RASTERIZATION & INPUT ASSEMBLY
    // =========================================================================

    public VulkanPipelineBuilder SetInputTopology(PrimitiveTopology topology)
    {
        _inputAssembly = new PipelineInputAssemblyStateCreateInfo
        {
            SType = StructureType.PipelineInputAssemblyStateCreateInfo,
            Topology = topology,
            PrimitiveRestartEnable = false
        };
        return this;
    }

    public VulkanPipelineBuilder SetPolygonMode(PolygonMode polygonMode)
    {
        _rasterizer.SType = StructureType.PipelineRasterizationStateCreateInfo;
        _rasterizer.PolygonMode = polygonMode;
        _rasterizer.LineWidth = 1.0f;
        return this;
    }

    public VulkanPipelineBuilder SetCullMode(CullModeFlags cullMode, FrontFace frontFace)
    {
        _rasterizer.SType = StructureType.PipelineRasterizationStateCreateInfo;
        _rasterizer.CullMode = CullModeFlags.None;
        _rasterizer.FrontFace = frontFace;
        _rasterizer.DepthClampEnable = false;
        _rasterizer.RasterizerDiscardEnable = false;
        _rasterizer.DepthBiasEnable = false;
        return this;
    }

    // =========================================================================
    // DEPTH & STENCIL STATES
    // =========================================================================

    public VulkanPipelineBuilder SetDepthTest(bool depthTest, bool depthWrite, CompareOp compareOp)
    {
        _depthStencil.SType = StructureType.PipelineDepthStencilStateCreateInfo;
        _depthStencil.DepthTestEnable = depthTest;
        _depthStencil.DepthWriteEnable = depthWrite;
        _depthStencil.DepthCompareOp = compareOp;
        _depthStencil.DepthBoundsTestEnable = false;
        _depthStencil.MinDepthBounds = 0.0f;
        _depthStencil.MaxDepthBounds = 1.0f;
        return this;
    }

    public VulkanPipelineBuilder SetStencilTest(bool stencilTest, StencilOpState front, StencilOpState back)
    {
        _depthStencil.SType = StructureType.PipelineDepthStencilStateCreateInfo;
        _depthStencil.StencilTestEnable = stencilTest;
        _depthStencil.Front = front;
        _depthStencil.Back = back;
        return this;
    }

    // =========================================================================
    // COLOR BLENDING & MULTI-ATTACHMENT
    // =========================================================================

    public VulkanPipelineBuilder SetColorBlending(bool blendEnable)
    {
        return SetMultiColorBlending(1, blendEnable);
    }

    public VulkanPipelineBuilder SetMultiColorBlending(int attachmentCount, bool blendEnable)
    {
        _colorBlendAttachments = new PipelineColorBlendAttachmentState[attachmentCount];
        for (int i = 0; i < attachmentCount; i++)
        {
            _colorBlendAttachments[i] = new PipelineColorBlendAttachmentState
            {
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                BlendEnable = blendEnable,
                SrcColorBlendFactor = BlendFactor.SrcAlpha,
                DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha,
                ColorBlendOp = BlendOp.Add,
                SrcAlphaBlendFactor = BlendFactor.One,
                DstAlphaBlendFactor = BlendFactor.Zero,
                AlphaBlendOp = BlendOp.Add
            };
        }
        return this;
    }

    public VulkanPipelineBuilder SetAdditiveBlending()
    {
        _colorBlendAttachments = new PipelineColorBlendAttachmentState[1]
        {
            new PipelineColorBlendAttachmentState
            {
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                BlendEnable = true,
                SrcColorBlendFactor = BlendFactor.One,
                DstColorBlendFactor = BlendFactor.One,
                ColorBlendOp = BlendOp.Add,
                SrcAlphaBlendFactor = BlendFactor.One,
                DstAlphaBlendFactor = BlendFactor.One,
                AlphaBlendOp = BlendOp.Add
            }
        };
        return this;
    }

    // =========================================================================
    // DYNAMIC RENDERING & LAYOUTS
    // =========================================================================

    public VulkanPipelineBuilder SetDynamicRenderingFormats(Format[] colorFormats, Format depthFormat)
    {
        Format* pFormats = null;
        if (colorFormats.Length > 0)
        {
            pFormats = (Format*)NativeMemory.Alloc((nuint)(sizeof(Format) * colorFormats.Length));
            fixed (Format* pSource = colorFormats)
            {
                Unsafe.CopyBlock(pFormats, pSource, (uint)(sizeof(Format) * colorFormats.Length));
            }
        }

        bool hasStencil = depthFormat == Format.D32SfloatS8Uint ||
                           depthFormat == Format.D24UnormS8Uint ||
                           depthFormat == Format.D16UnormS8Uint;

        _pipelineRenderingInfo = new PipelineRenderingCreateInfo
        {
            SType = StructureType.PipelineRenderingCreateInfo,
            ColorAttachmentCount = (uint)colorFormats.Length,
            PColorAttachmentFormats = pFormats,
            DepthAttachmentFormat = depthFormat,
            StencilAttachmentFormat = hasStencil ? depthFormat : Format.Undefined
        };

        return this;
    }

    public VulkanPipelineBuilder AddDescriptorSetLayout(DescriptorSetLayout layout)
    {
        _descriptorSetLayouts.Add(layout);
        return this;
    }

    // =========================================================================
    // PUSH CONSTANTS
    // =========================================================================

    public VulkanPipelineBuilder AddPushConstantRange(ShaderStageFlags stageFlags, uint offset, uint size)
    {
        _pushConstantRanges.Add(new PushConstantRange
        {
            StageFlags = stageFlags,
            Offset = offset,
            Size = size
        });
        return this;
    }

    // =========================================================================
    // BUILD PIPELINE
    // =========================================================================

    public VulkanPipelineBuilder Build()
    {
        // 1. Pipeline Layout Creation
        var layoutsArray = _descriptorSetLayouts.ToArray();
        var pushConstantsArray = _pushConstantRanges.ToArray();

        fixed (DescriptorSetLayout* pLayouts = layoutsArray)
        fixed (PushConstantRange* pPushConstants = pushConstantsArray)
        {
            PipelineLayoutCreateInfo layoutInfo = new()
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = (uint)layoutsArray.Length,
                PSetLayouts = pLayouts,
                PushConstantRangeCount = (uint)pushConstantsArray.Length,
                PPushConstantRanges = pPushConstants
            };

            Result layoutResult = _vk.CreatePipelineLayout(_device, &layoutInfo, null, out var pipelineLayout);
            if (layoutResult != Result.Success)
                throw new Exception($"[VulkanPipelineBuilder] Failed to create Pipeline Layout! Result: {layoutResult}");

            PipelineLayout = pipelineLayout;
        }

        // 2. Dynamic States
        DynamicState* dynamicStates = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
        PipelineDynamicStateCreateInfo dynamicState = new()
        {
            SType = StructureType.PipelineDynamicStateCreateInfo,
            DynamicStateCount = 2,
            PDynamicStates = dynamicStates
        };

        PipelineViewportStateCreateInfo viewportState = new()
        {
            SType = StructureType.PipelineViewportStateCreateInfo,
            ViewportCount = 1,
            ScissorCount = 1
        };

        // 3. Build Graphics Pipeline safely
        var stagesArray = _shaderStages.ToArray();
        fixed (PipelineShaderStageCreateInfo* pStages = stagesArray)
        fixed (PipelineColorBlendAttachmentState* pAttachments = _colorBlendAttachments)
        {
            fixed (PipelineVertexInputStateCreateInfo* pVertexInput = &_vertexInputInfo)
            fixed (PipelineInputAssemblyStateCreateInfo* pInputAssembly = &_inputAssembly)
            fixed (PipelineRasterizationStateCreateInfo* pRasterizer = &_rasterizer)
            fixed (PipelineMultisampleStateCreateInfo* pMultisampling = &_multisampling)
            fixed (PipelineDepthStencilStateCreateInfo* pDepthStencil = &_depthStencil)
            fixed (PipelineRenderingCreateInfo* pRenderingInfo = &_pipelineRenderingInfo)
            {
                PipelineColorBlendStateCreateInfo colorBlending = new()
                {
                    SType = StructureType.PipelineColorBlendStateCreateInfo,
                    LogicOpEnable = false,
                    AttachmentCount = (uint)_colorBlendAttachments.Length,
                    PAttachments = pAttachments
                };

                GraphicsPipelineCreateInfo pipelineInfo = new()
                {
                    SType = StructureType.GraphicsPipelineCreateInfo,
                    PNext = pRenderingInfo,
                    StageCount = (uint)stagesArray.Length,
                    PStages = pStages,
                    PVertexInputState = pVertexInput,
                    PInputAssemblyState = pInputAssembly,
                    PViewportState = &viewportState,
                    PRasterizationState = pRasterizer,
                    PMultisampleState = pMultisampling,
                    PDepthStencilState = pDepthStencil,
                    PColorBlendState = &colorBlending,
                    PDynamicState = &dynamicState,
                    Layout = PipelineLayout,
                    RenderPass = default,
                    Subpass = 0
                };

                Pipeline pipeline;
                Result result = _vk.CreateGraphicsPipelines(_device, default, 1, &pipelineInfo, null, &pipeline);
                if (result != Result.Success)
                    throw new Exception($"[VulkanPipelineBuilder] Failed to build Graphics Pipeline! Result: {result}");

                Pipeline = pipeline;
            }
        }

        CleanupShaderModules();

        // Enforce immediate verification of pipeline handles
        ThrowIfInvalidPipeline();

        return this;
    }

    private PipelineShaderStageCreateInfo CreateShaderStage(byte[] spirv, ShaderStageFlags stage)
    {
        fixed (byte* pCode = spirv)
        {
            ShaderModuleCreateInfo createInfo = new()
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)spirv.Length,
                PCode = (uint*)pCode
            };

            if (_vk.CreateShaderModule(_device, &createInfo, null, out var shaderModule) != Result.Success)
                throw new Exception($"[VulkanPipelineBuilder] Failed to create shader module for stage: {stage}");

            nint pMain = Marshal.StringToHGlobalAnsi("main");
            _allocatedStrings.Add(pMain);

            return new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = stage,
                Module = shaderModule,
                PName = (byte*)pMain
            };
        }
    }

    private void CleanupShaderModules()
    {
        foreach (var stage in _shaderStages)
        {
            if (stage.Module.Handle != 0)
                _vk.DestroyShaderModule(_device, stage.Module, null);
        }

        foreach (var ptr in _allocatedStrings)
        {
            Marshal.FreeHGlobal(ptr);
        }

        if (_vertexInputInfo.PVertexBindingDescriptions != null)
            NativeMemory.Free(_vertexInputInfo.PVertexBindingDescriptions);

        if (_vertexInputInfo.PVertexAttributeDescriptions != null)
            NativeMemory.Free(_vertexInputInfo.PVertexAttributeDescriptions);

        if (_pipelineRenderingInfo.PColorAttachmentFormats != null)
            NativeMemory.Free(_pipelineRenderingInfo.PColorAttachmentFormats);
    }
}
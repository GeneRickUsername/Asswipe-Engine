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
    private readonly List<nint> _allocatedStrings = new(); // For Marshalling "main" strings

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
        _rasterizer.CullMode = cullMode;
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

        _pipelineRenderingInfo = new PipelineRenderingCreateInfo
        {
            SType = StructureType.PipelineRenderingCreateInfo,
            ColorAttachmentCount = (uint)colorFormats.Length,
            PColorAttachmentFormats = pFormats,
            DepthAttachmentFormat = depthFormat,
            StencilAttachmentFormat = depthFormat // For stencil light volumes
        };

        return this;
    }

    public VulkanPipelineBuilder AddDescriptorSetLayout(DescriptorSetLayout layout)
    {
        _descriptorSetLayouts.Add(layout);
        return this;
    }

    // =========================================================================
    // BUILD PIPELINE
    // =========================================================================

    public VulkanPipelineBuilder Build()
    {
        // 1. Pipeline Layout Creation
        fixed (DescriptorSetLayout* pLayouts = _descriptorSetLayouts.ToArray())
        {
            PipelineLayoutCreateInfo layoutInfo = new()
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = (uint)_descriptorSetLayouts.Count,
                PSetLayouts = pLayouts
            };

            if (_vk.CreatePipelineLayout(_device, &layoutInfo, null, out var pipelineLayout) != Result.Success)
                throw new Exception("[VulkanPipelineBuilder] Failed to create Pipeline Layout!");

            PipelineLayout = pipelineLayout;
        }

        // 2. Dynamic States (Viewport & Scissor)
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

        // 3. Color Blend State
        fixed (PipelineColorBlendAttachmentState* pAttachments = _colorBlendAttachments)
        {
            PipelineColorBlendStateCreateInfo colorBlending = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                LogicOpEnable = false,
                AttachmentCount = (uint)_colorBlendAttachments.Length,
                PAttachments = pAttachments
            };

            // 4. Attach Dynamic Rendering info to pNext chain
            fixed (PipelineRenderingCreateInfo* pRenderingInfo = &_pipelineRenderingInfo)
            fixed (PipelineShaderStageCreateInfo* pStages = _shaderStages.ToArray())
            {
                GraphicsPipelineCreateInfo pipelineInfo = new()
                {
                    SType = StructureType.GraphicsPipelineCreateInfo,
                    PNext = pRenderingInfo,
                    StageCount = (uint)_shaderStages.Count,
                    PStages = pStages,
                    PVertexInputState = (PipelineVertexInputStateCreateInfo*)Unsafe.AsPointer(ref _vertexInputInfo),
                    PInputAssemblyState = (PipelineInputAssemblyStateCreateInfo*)Unsafe.AsPointer(ref _inputAssembly),
                    PViewportState = &viewportState,
                    PRasterizationState = (PipelineRasterizationStateCreateInfo*)Unsafe.AsPointer(ref _rasterizer),
                    PMultisampleState = (PipelineMultisampleStateCreateInfo*)Unsafe.AsPointer(ref _multisampling),
                    PDepthStencilState = (PipelineDepthStencilStateCreateInfo*)Unsafe.AsPointer(ref _depthStencil),
                    PColorBlendState = &colorBlending,
                    PDynamicState = &dynamicState,
                    Layout = PipelineLayout,
                    RenderPass = default, // Zero renderpass handle due to Dynamic Rendering
                    Subpass = 0
                };

                if (_vk.CreateGraphicsPipelines(_device, default, 1, &pipelineInfo, null, out var pipeline) != Result.Success)
                    throw new Exception("[VulkanPipelineBuilder] Failed to build Graphics Pipeline!");

                Pipeline = pipeline;
            }
        }

        CleanupShaderModules();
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
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Engine.Graphics.Vulkan;

public class VulkanPipelineBuilder : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;

    public Pipeline Pipeline { get; private set; }
    public PipelineLayout PipelineLayout { get; private set; }

    public VulkanPipelineBuilder(Vk vk, Device device)
    {
        _vk = vk;
        _device = device;
    }

    public unsafe void BuildPipeline(
        ReadOnlySpan<byte> vertShaderCode,
        ReadOnlySpan<byte> fragShaderCode,
        ReadOnlySpan<Format> colorAttachmentFormats, // Changed to Span for MRT (G-Buffer) support
        VertexInputBindingDescription bindingDescription,
        ReadOnlySpan<VertexInputAttributeDescription> attributeDescriptions,
        ReadOnlySpan<DescriptorSetLayout> descriptorSetLayouts = default, // Support for Descriptor Sets
        Format depthFormat = Format.Undefined,
        bool depthWrite = true,
        bool enableAlphaBlending = false, // Disabled by default for G-Buffer / Deferred
        CullModeFlags cullMode = CullModeFlags.BackBit)
    {
        ShaderModule vertShaderModule = CreateShaderModule(vertShaderCode);
        ShaderModule fragShaderModule = CreateShaderModule(fragShaderCode);

        nint mainEntryPoint = Marshal.StringToHGlobalAnsi("main");

        try
        {
            PipelineShaderStageCreateInfo vertStageInfo = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.VertexBit,
                Module = vertShaderModule,
                PName = (byte*)mainEntryPoint
            };

            PipelineShaderStageCreateInfo fragStageInfo = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.FragmentBit,
                Module = fragShaderModule,
                PName = (byte*)mainEntryPoint
            };

            PipelineShaderStageCreateInfo* shaderStages = stackalloc PipelineShaderStageCreateInfo[] { vertStageInfo, fragStageInfo };

            // 1. Dynamic Vertex Input Configuration
            fixed (VertexInputAttributeDescription* pAttributes = attributeDescriptions)
            {
                PipelineVertexInputStateCreateInfo vertexInputInfo = new PipelineVertexInputStateCreateInfo
                {
                    SType = StructureType.PipelineVertexInputStateCreateInfo,
                    VertexBindingDescriptionCount = (uint)(bindingDescription.GetHashCode() == 0 ? 0 : 1),
                    PVertexBindingDescriptions = bindingDescription.GetHashCode() == 0 ? null : &bindingDescription,
                    VertexAttributeDescriptionCount = (uint)attributeDescriptions.Length,
                    PVertexAttributeDescriptions = attributeDescriptions.Length > 0 ? pAttributes : null
                };

                PipelineInputAssemblyStateCreateInfo inputAssembly = new PipelineInputAssemblyStateCreateInfo
                {
                    SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                    Topology = PrimitiveTopology.TriangleList,
                    PrimitiveRestartEnable = false
                };

                // 2. Depth Stencil Configuration
                bool useDepth = depthFormat != Format.Undefined;
                PipelineDepthStencilStateCreateInfo depthStencilInfo = new()
                {
                    SType = StructureType.PipelineDepthStencilStateCreateInfo,
                    DepthTestEnable = useDepth,
                    DepthWriteEnable = useDepth && depthWrite,
                    DepthCompareOp = CompareOp.LessOrEqual,
                    DepthBoundsTestEnable = false,
                    StencilTestEnable = false
                };

                // 3. Dynamic States
                DynamicState* dynamicStates = stackalloc DynamicState[] { DynamicState.Viewport, DynamicState.Scissor };
                PipelineDynamicStateCreateInfo dynamicState = new PipelineDynamicStateCreateInfo
                {
                    SType = StructureType.PipelineDynamicStateCreateInfo,
                    DynamicStateCount = 2,
                    PDynamicStates = dynamicStates
                };

                PipelineViewportStateCreateInfo viewportState = new PipelineViewportStateCreateInfo
                {
                    SType = StructureType.PipelineViewportStateCreateInfo,
                    ViewportCount = 1,
                    ScissorCount = 1
                };

                // 4. Rasterizer
                PipelineRasterizationStateCreateInfo rasterizer = new PipelineRasterizationStateCreateInfo
                {
                    SType = StructureType.PipelineRasterizationStateCreateInfo,
                    DepthClampEnable = false,
                    RasterizerDiscardEnable = false,
                    PolygonMode = PolygonMode.Fill,
                    LineWidth = 1.0f,
                    CullMode = cullMode,
                    FrontFace = FrontFace.CounterClockwise,
                    DepthBiasEnable = false,
                };

                PipelineMultisampleStateCreateInfo multisampling = new PipelineMultisampleStateCreateInfo
                {
                    SType = StructureType.PipelineMultisampleStateCreateInfo,
                    SampleShadingEnable = false,
                    RasterizationSamples = SampleCountFlags.Count1Bit
                };

                // 5. Blending Configuration per Color Attachment (MRT Support)
                var colorBlendAttachments = stackalloc PipelineColorBlendAttachmentState[colorAttachmentFormats.Length];
                for (int i = 0; i < colorAttachmentFormats.Length; i++)
                {
                    colorBlendAttachments[i] = new PipelineColorBlendAttachmentState
                    {
                        ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                        BlendEnable = enableAlphaBlending,
                        SrcColorBlendFactor = BlendFactor.SrcAlpha,
                        DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha,
                        ColorBlendOp = BlendOp.Add,
                        SrcAlphaBlendFactor = BlendFactor.One,
                        DstAlphaBlendFactor = BlendFactor.Zero,
                        AlphaBlendOp = BlendOp.Add,
                    };
                }

                PipelineColorBlendStateCreateInfo colorBlending = new PipelineColorBlendStateCreateInfo
                {
                    SType = StructureType.PipelineColorBlendStateCreateInfo,
                    LogicOpEnable = false,
                    AttachmentCount = (uint)colorAttachmentFormats.Length,
                    PAttachments = colorBlendAttachments
                };

                // 6. Push Constants & Descriptor Set Layouts
                PushConstantRange pushConstantRange = new PushConstantRange
                {
                    StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                    Offset = 0,
                    Size = (uint)sizeof(System.Numerics.Matrix4x4)
                };

                fixed (DescriptorSetLayout* pSetLayouts = descriptorSetLayouts)
                {
                    PipelineLayoutCreateInfo pipelineLayoutInfo = new PipelineLayoutCreateInfo
                    {
                        SType = StructureType.PipelineLayoutCreateInfo,
                        SetLayoutCount = (uint)descriptorSetLayouts.Length,
                        PSetLayouts = pSetLayouts,
                        PushConstantRangeCount = 1,
                        PPushConstantRanges = &pushConstantRange
                    };

                    if (_vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out var pipelineLayout) != Result.Success)
                    {
                        throw new Exception("[VulkanPipelineBuilder] Failed to create Pipeline Layout.");
                    }
                    PipelineLayout = pipelineLayout;
                }

                // 7. Dynamic Rendering Info (Vulkan 1.3)
                fixed (Format* pColorFormats = colorAttachmentFormats)
                {
                    PipelineRenderingCreateInfo renderingCreateInfo = new PipelineRenderingCreateInfo
                    {
                        SType = StructureType.PipelineRenderingCreateInfo,
                        ColorAttachmentCount = (uint)colorAttachmentFormats.Length,
                        PColorAttachmentFormats = pColorFormats,
                        DepthAttachmentFormat = depthFormat
                    };

                    GraphicsPipelineCreateInfo pipelineInfo = new GraphicsPipelineCreateInfo
                    {
                        SType = StructureType.GraphicsPipelineCreateInfo,
                        PNext = &renderingCreateInfo,
                        PDepthStencilState = &depthStencilInfo,
                        StageCount = 2,
                        PStages = shaderStages,
                        PVertexInputState = &vertexInputInfo,
                        PInputAssemblyState = &inputAssembly,
                        PViewportState = &viewportState,
                        PRasterizationState = &rasterizer,
                        PMultisampleState = &multisampling,
                        PColorBlendState = &colorBlending,
                        PDynamicState = &dynamicState,
                        Layout = PipelineLayout,
                        Subpass = 0
                    };

                    if (_vk.CreateGraphicsPipelines(_device, default, 1, &pipelineInfo, null, out var pipeline) != Result.Success)
                    {
                        throw new Exception("[VulkanPipelineBuilder] Failed to create Graphics Pipeline.");
                    }
                    Pipeline = pipeline;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(mainEntryPoint);
            _vk.DestroyShaderModule(_device, vertShaderModule, null);
            _vk.DestroyShaderModule(_device, fragShaderModule, null);
        }
    }

    private unsafe ShaderModule CreateShaderModule(ReadOnlySpan<byte> code)
    {
        fixed (byte* codePtr = code)
        {
            ShaderModuleCreateInfo createInfo = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)code.Length,
                PCode = (uint*)codePtr
            };

            if (_vk.CreateShaderModule(_device, &createInfo, null, out var shaderModule) != Result.Success)
            {
                throw new Exception("[VulkanPipelineBuilder] Failed to create Shader Module.");
            }

            return shaderModule;
        }
    }

    public unsafe void Dispose()
    {
        if (Pipeline.Handle != 0) _vk.DestroyPipeline(_device, Pipeline, null);
        if (PipelineLayout.Handle != 0) _vk.DestroyPipelineLayout(_device, PipelineLayout, null);
    }
}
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
        Format colorAttachmentFormat,
        Format depthFormat = Format.Undefined)
    {
        // 1. Create Shader Modules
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
                PName = (byte*) mainEntryPoint
            };

            PipelineShaderStageCreateInfo fragStageInfo = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.FragmentBit,
                Module = fragShaderModule,
                PName = (byte*) mainEntryPoint
            };

            PipelineShaderStageCreateInfo* shaderStages = stackalloc PipelineShaderStageCreateInfo[] { vertStageInfo, fragStageInfo };

            // 2. Vertex Input Layout (Matches a standard Position + Color/UV Vertex struct)
            VertexInputBindingDescription bindingDescription = new VertexInputBindingDescription
            {
                Binding = 0,
                Stride = 32, // e.g., Vector3 Position (12 bytes) + Vector3 Normal (12 bytes) + Vector2 UV (8 bytes)
                InputRate = VertexInputRate.Vertex
            };

            VertexInputAttributeDescription* attributeDescriptions = stackalloc VertexInputAttributeDescription[]
            {
                new VertexInputAttributeDescription { Binding = 0, Location = 0, Format = Format.R32G32B32Sfloat, Offset = 0 },  // Position
                new VertexInputAttributeDescription { Binding = 0, Location = 1, Format = Format.R32G32B32Sfloat, Offset = 12 }, // Normal
                new VertexInputAttributeDescription { Binding = 0, Location = 2, Format = Format.R32G32Sfloat, Offset = 24 }   // UV
            };

            PipelineVertexInputStateCreateInfo vertexInputInfo = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &bindingDescription,
                VertexAttributeDescriptionCount = 3,
                PVertexAttributeDescriptions = attributeDescriptions
            };

            // 3. Input Assembly
            PipelineInputAssemblyStateCreateInfo inputAssembly = new PipelineInputAssemblyStateCreateInfo
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList,
                PrimitiveRestartEnable = false
            };

            bool useDepth = depthFormat != Format.Undefined;
            PipelineDepthStencilStateCreateInfo depthStencil = new()
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = true,
                DepthWriteEnable = true,
                DepthCompareOp = CompareOp.LessOrEqual, // Draw pixels closer to camera
                DepthBoundsTestEnable = false,
                StencilTestEnable = false
            };

            // 4. Dynamic Viewport and Scissor State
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

            // 5. Rasterizer Configuration (Disable Culling for testing)
            PipelineRasterizationStateCreateInfo rasterizer = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                DepthClampEnable = false,
                RasterizerDiscardEnable = false,
                PolygonMode = PolygonMode.Fill,
                LineWidth = 1.0f,
                CullMode = CullModeFlags.None, // Set to None so geometry won't disappear if wound backwards
                FrontFace = FrontFace.Clockwise,
                DepthBiasEnable = false
            };

            // 6. Multisampling
            PipelineMultisampleStateCreateInfo multisampling = new PipelineMultisampleStateCreateInfo
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                SampleShadingEnable = false,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            // 7. Color Blending
            PipelineColorBlendAttachmentState colorBlendAttachment = new PipelineColorBlendAttachmentState
            {
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                BlendEnable = true,
                SrcColorBlendFactor = BlendFactor.SrcAlpha,
                DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha,
                ColorBlendOp = BlendOp.Add,
                SrcAlphaBlendFactor = BlendFactor.One,
                DstAlphaBlendFactor = BlendFactor.Zero,
                AlphaBlendOp = BlendOp.Add,
            };

            PipelineColorBlendStateCreateInfo colorBlending = new PipelineColorBlendStateCreateInfo
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                LogicOpEnable = false,
                AttachmentCount = 1,
                PAttachments = &colorBlendAttachment
            };

            // 8. Pipeline Layout & Push Constants (Allows Matrix4x4 MVP in VulkanRenderSystem)
            PushConstantRange pushConstantRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.VertexBit,
                Offset = 0,
                Size = (uint)sizeof(System.Numerics.Matrix4x4)
            };

            PipelineLayoutCreateInfo pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushConstantRange
            };

            if (_vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out var pipelineLayout) != Result.Success)
            {
                throw new Exception("[VulkanPipelineBuilder] Failed to create Pipeline Layout.");
            }
            PipelineLayout = pipelineLayout;

            // 9. Vulkan 1.3 Dynamic Rendering Attachment Info

            PipelineRenderingCreateInfo renderingCreateInfo = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                ColorAttachmentCount = 1,
                PColorAttachmentFormats = &colorAttachmentFormat,
                DepthAttachmentFormat = depthFormat
            };

            PipelineDepthStencilStateCreateInfo depthStencilInfo = new()
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = true,          // Enable depth testing
                DepthWriteEnable = true,         // Enable writing to depth buffer
                DepthCompareOp = CompareOp.Less, // Use standard depth comparison
                DepthBoundsTestEnable = false,
                StencilTestEnable = false
            };

            // 10. Pipeline Creation
            GraphicsPipelineCreateInfo pipelineInfo = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                PNext = &renderingCreateInfo, // Enables VK_KHR_dynamic_rendering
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
        finally
        {
            // Free unmanaged string allocation
            Marshal.FreeHGlobal(mainEntryPoint);

            // Destroy temporary shader modules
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
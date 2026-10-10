using Asswipe.Engine.Graphics;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Engine.Managers;

public class VulkanPipelineManager : IDisposable
{
    private readonly VulkanContext _vulkan;
    private readonly Dictionary<string, (VulkanPipelineBuilder Builder, Pipeline Pipeline, PipelineLayout Layout)> _pipelines = new();

    // Keep legacy properties if needed elsewhere, or fetch from dictionary
    public VulkanPipelineBuilder GBufferPipelineBuilder => _pipelines["gbuffer"].Builder;
    public VulkanPipelineBuilder TextPipelineBuilder => _pipelines["text"].Builder;
    public VulkanPipelineBuilder DeferredLightingPipelineBuilder => _pipelines["deferred_lighting"].Builder;

    public VulkanPipelineManager(VulkanContext vulkan)
    {
        _vulkan = vulkan;
    }

    /// <summary>
    /// Register an already-built VulkanPipelineBuilder under a unique name/ID.
    /// </summary>
    public void RegisterPipeline(string name, VulkanPipelineBuilder builder)
    {
        _pipelines[name] = (builder, builder.Pipeline, builder.PipelineLayout);
    }

    /// <summary>
    /// Procedurally compile and register a graphics pipeline.
    /// </summary>
    public VulkanPipelineBuilder RegisterPipeline(
        string name,
        string vertShaderPath,
        string? fragShaderPath,
        Format[] colorFormats,
        Format depthFormat,
        FoxPipelineFactory.PipelineConfig config,
        DescriptorSetLayout[]? layouts = null,
        VertexInputBindingDescription? vertexBinding = null,
        VertexInputAttributeDescription[]? vertexAttributes = null)
    {
        using var compiler = new RuntimeShaderCompiler();

        byte[] vertBytes = compiler.LoadShaderFromFile(vertShaderPath, ShaderKind.VertexShader);
        byte[]? fragBytes = !string.IsNullOrEmpty(fragShaderPath)
            ? compiler.LoadShaderFromFile(fragShaderPath, ShaderKind.FragmentShader)
            : null;

        var builder = FoxPipelineFactory.BuildGraphicsPipeline(
            _vulkan.Vk,
            _vulkan.Device,
            vertBytes,
            fragBytes,
            colorFormats,
            depthFormat,
            config,
            layouts,
            vertexBinding,
            vertexAttributes
        );

        _pipelines[name] = (builder, builder.Pipeline, builder.PipelineLayout);
        return builder;
    }

    /// <summary>
    /// Retrieve a registered procedural pipeline builder by name.
    /// </summary>
    public VulkanPipelineBuilder GetPipeline(string name)
    {
        if (_pipelines.TryGetValue(name, out var entry))
            return entry.Builder;

        throw new KeyNotFoundException($"[VulkanPipelineManager] Pipeline with name '{name}' was not found.");
    }

    /// <summary>
    /// Initial procedural batch compilation matching your engine setup.
    /// </summary>
    public void CompilePipelines(
        Format colorFormat,
        Format depthFormat,
        DescriptorSetLayout gBufferMaterialLayout,
        DescriptorSetLayout gBufferSkinningLayout,
        DescriptorSetLayout deferredSet0Layout,
        DescriptorSetLayout shadowSet1Layout)
    {
        Format[] gBufferFormats = { Format.R8G8B8A8Unorm, Format.R8G8B8A8Unorm, Format.R8G8B8A8Unorm };

        // 1. Standard G-Buffer Pipeline
        RegisterPipeline(
            "gbuffer",
            "Assets/Shaders/gbuffer.vert",
            "Assets/Shaders/gbuffer.frag",
            gBufferFormats,
            depthFormat,
            new FoxPipelineFactory.PipelineConfig(PushConstantSize: 64),
            new[] { gBufferMaterialLayout, gBufferSkinningLayout },
            Vertex.GetBindingDescription(),
            Vertex.GetAttributeDescriptions()
        );

        // 2. 3D Text Pipeline
        RegisterPipeline(
            "text",
            "Assets/Shaders/text.vert",
            "Assets/Shaders/text.frag",
            gBufferFormats,
            depthFormat,
            new FoxPipelineFactory.PipelineConfig(
                CullMode: CullModeFlags.None,
                DepthTest: true,
                DepthWrite: false,
                DepthOp: CompareOp.LessOrEqual,
                BlendEnable: true
            ),
            new[] { gBufferMaterialLayout },
            Vertex.GetBindingDescription(),
            Vertex.GetAttributeDescriptions()
        );

        // 3. Deferred Lighting Pipeline
        RegisterPipeline(
            "deferred_lighting",
            "Assets/Shaders/deferred_lighting.vert",
            "Assets/Shaders/deferred_lighting.frag",
            new[] { colorFormat },
            Format.Undefined,
            new FoxPipelineFactory.PipelineConfig(
                CullMode: CullModeFlags.None,
                DepthTest: false,
                DepthWrite: false,
                DepthOp: CompareOp.Always,
                AdditiveBlend: true,
                PushConstantSize: 128 // Or sizeof(DeferredLightingPushConstants)
            ),
            new[] { deferredSet0Layout, shadowSet1Layout }
        );
    }

    public void Dispose()
    {
        // Pipeline handles are typically managed/destroyed inside your builders or pass classes,
        // but you can clear the dictionary mappings here safely.
        _pipelines.Clear();
    }
}
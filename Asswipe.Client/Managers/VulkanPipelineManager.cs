using Asswipe.Client.Graphics.Ground;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Client.Managers;

public class VulkanPipelineManager : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private PrototypeManager _proto = default!;

    private readonly Dictionary<string, (VulkanPipelineBuilder Builder, Pipeline Pipeline, PipelineLayout Layout)> _pipelines = new();
    private readonly Dictionary<string, DescriptorSetLayout> _descriptorSetLayouts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>DescriptorSetLayouts compiled from DescriptorSetPrototypes, keyed by prototype id.</summary>
    public IReadOnlyDictionary<string, DescriptorSetLayout> DescriptorSetLayouts => _descriptorSetLayouts;

    public bool TryGetPipeline(string name, out VulkanPipelineBuilder builder)
    {
        if (_pipelines.TryGetValue(name, out var entry))
        {
            builder = entry.Builder;
            return true;
        }

        builder = null!;
        return false;
    }

    // Keep legacy properties if needed elsewhere, or fetch from dictionary
    public VulkanPipelineBuilder GBufferPipelineBuilder => _pipelines["gbuffer"].Builder;
    public VulkanPipelineBuilder TextPipelineBuilder => _pipelines["text"].Builder;
    public VulkanPipelineBuilder DeferredLightingPipelineBuilder => _pipelines["deferred_lighting"].Builder;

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
            vertexAttributes,
            _vulkan.PipelineCache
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
            new FoxPipelineFactory.PipelineConfig(DepthOp: CompareOp.Greater, PushConstantSize: 64), // reversed Z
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
                DepthOp: CompareOp.GreaterOrEqual, // reversed Z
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


    /// <summary>
    /// Compiles all registered DescriptorSetPrototypes into Vulkan DescriptorSetLayouts and returns a mapping of prototype IDs to layouts.
    /// </summary>
    public Dictionary<ProtoId<DescriptorSetPrototype>, DescriptorSetLayout> CompileDescriptorSetPrototypes()
    {
        var layoutMap = new Dictionary<ProtoId<DescriptorSetPrototype>, DescriptorSetLayout>();

        if (!_proto._dataPrototypes.TryGetValue(typeof(DescriptorSetPrototype), out var dict))
        {
            LogInfo("No DescriptorSetPrototypes registered to compile.");
            return layoutMap;
        }

        foreach (var (id, protoObj) in dict)
        {
            var proto = (DescriptorSetPrototype)protoObj;

            DescriptorSetLayoutBinding[] bindings = proto.Bindings.Select(b => new DescriptorSetLayoutBinding
            {
                Binding = b.Binding,
                DescriptorType = Enum.Parse<DescriptorType>(b.DescriptorType, true),
                DescriptorCount = b.Count,
                StageFlags = b.StageFlags
            }).ToArray();

            DescriptorSetLayout layout = FoxPipelineFactory.CreateDescriptorSetLayout(_vulkan.Vk, _vulkan.Device, bindings);
            layoutMap[id] = layout;
            _descriptorSetLayouts[id] = layout;
            LogInfo($"Successfully compiled procedural DescriptorSetLayout: '{id}'");
        }

        return layoutMap;
    }

    /// <summary>
    /// Automatically finds all loaded ShaderPrototypes and compiles them into active Vulkan Pipelines using metadata.
    /// </summary>
    public void CompileShaderPrototypes(VulkanPipelineManager pipelineManager)
    {
        if (!_proto._dataPrototypes.TryGetValue(typeof(ShaderPrototype), out var shaderDict))
        {
            LogInfo("[PrototypeManager] No ShaderPrototypes registered to compile.");
            return;
        }

        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        Format defaultDepthFormat = _vulkan.FindDepthFormat();
        Format swapchainFormat = _vulkan.PrimaryTarget.Swapchain.ImageFormat;

        // Layout mapping dictionary to link prototype names to engine descriptor layouts
        var layoutMap = CompileDescriptorSetPrototypes();
        using var compiler = new RuntimeShaderCompiler();

        foreach (var (id, protoObj) in shaderDict)
        {
            var proto = (ShaderPrototype)protoObj;

            // 1. Parse Color Formats
            Format[] colorFormats = proto.ColorFormats.Select(f => f.Equals("Swapchain", StringComparison.OrdinalIgnoreCase)
                ? swapchainFormat
                : Enum.Parse<Format>(f, true)).ToArray();

            // 2. Parse Depth Format
            Format depthFormat = proto.DepthFormat.Equals("None", StringComparison.OrdinalIgnoreCase)
                ? Format.Undefined
                : (proto.DepthFormat.Equals("DeviceDefault", StringComparison.OrdinalIgnoreCase) ? defaultDepthFormat : Enum.Parse<Format>(proto.DepthFormat, true));

            // 3. Resolve Descriptor Layouts
            DescriptorSetLayout[] resolvedLayouts = proto.DescriptorLayouts
                .Select(name => layoutMap.TryGetValue(name, out var layout) ? layout : throw new KeyNotFoundException($"Descriptor layout '{name}' not found for shader '{id}'"))
                .ToArray();

            // 4. Load SPIR-V Bytes from Disk
            byte[] vertSpirv = compiler.LoadShaderFromFile(proto.VertexShaderPath, ShaderKind.VertexShader);
            byte[]? fragSpirv = !string.IsNullOrEmpty(proto.FragmentShaderPath)
                ? compiler.LoadShaderFromFile(proto.FragmentShaderPath, ShaderKind.FragmentShader)
                : null;

            // 5. Pack Configuration
            var config = new FoxPipelineFactory.PipelineConfig(
                CullMode: proto.CullMode,
                DepthTest: proto.DepthTest,
                DepthWrite: proto.DepthWrite,
                DepthOp: proto.DepthCompareOp,
                BlendEnable: proto.BlendEnable,
                AdditiveBlend: proto.AdditiveBlend,
                PushConstantSize: proto.PushConstantSize,
                PushStages: proto.PushStages,
                ColorWriteMasks: proto.ColorWriteMasks.Count > 0
                    ? proto.ColorWriteMasks.Select(FoxPipelineFactory.ParseColorWriteMask).ToArray()
                    : null
            );

            // 6. Resolve vertex input layout
            (VertexInputBindingDescription? binding, VertexInputAttributeDescription[]? attributes) = proto.VertexLayout.ToLowerInvariant() switch
            {
                "ui" => (UiVertex.GetBindingDescription(), UiVertex.GetAttributeDescriptions()),
                "ground" => (GroundVertex.GetBindingDescription(), GroundVertex.GetAttributeDescriptions()),
                "none" => ((VertexInputBindingDescription?)null, (VertexInputAttributeDescription[]?)null),
                _ => (Vertex.GetBindingDescription(), Vertex.GetAttributeDescriptions())
            };

            // 7. Build Graphics Pipeline via FoxPipelineFactory
            var builder = FoxPipelineFactory.BuildGraphicsPipeline(
                vk,
                device,
                vertSpirv,
                fragSpirv,
                colorFormats,
                depthFormat,
                config,
                resolvedLayouts,
                binding,
                attributes,
                _vulkan.PipelineCache
            );

            // 8. Register compiled pipeline into PipelineManager under prototype ID
            pipelineManager.RegisterPipeline(id, builder);
            LogInfo($"Successfully compiled procedural shader prototype pipeline: '{id}'");
        }
    }

    public unsafe void Dispose()
    {
        // Destroy every pipeline/layout this manager compiled (deduplicated: a builder may be registered under several names)
        var destroyedPipelines = new HashSet<ulong>();
        var destroyedLayouts = new HashSet<ulong>();

        foreach (var (_, pipeline, layout) in _pipelines.Values)
        {
            if (pipeline.Handle != 0 && destroyedPipelines.Add(pipeline.Handle))
                _vulkan.Vk.DestroyPipeline(_vulkan.Device, pipeline, null);

            if (layout.Handle != 0 && destroyedLayouts.Add(layout.Handle))
                _vulkan.Vk.DestroyPipelineLayout(_vulkan.Device, layout, null);
        }

        foreach (var layout in _descriptorSetLayouts.Values)
        {
            if (layout.Handle != 0)
                _vulkan.Vk.DestroyDescriptorSetLayout(_vulkan.Device, layout, null);
        }

        _pipelines.Clear();
        _descriptorSetLayouts.Clear();
    }
}

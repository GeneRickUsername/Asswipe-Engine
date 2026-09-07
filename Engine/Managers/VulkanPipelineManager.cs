using System;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Managers;

public class VulkanPipelineManager : IDisposable
{
    private readonly VulkanContext _vulkan;

    public VulkanPipelineBuilder GBufferPipelineBuilder { get; private set; }
    public VulkanPipelineBuilder TextPipelineBuilder { get; private set; }
    public VulkanPipelineBuilder DeferredLightingPipelineBuilder { get; private set; }

    public VulkanPipelineManager(VulkanContext vulkan)
    {
        _vulkan = vulkan;
    }

    public void CompilePipelines(
        Format colorFormat,
        Format depthFormat,
        DescriptorSetLayout gBufferMaterialLayout,
        DescriptorSetLayout gBufferSkinningLayout,
        DescriptorSetLayout deferredSet0Layout,
        DescriptorSetLayout shadowSet1Layout)
    {
        using var compiler = new RuntimeShaderCompiler();
        byte[] gbufferVert = compiler.LoadShaderFromFile("Assets/Shaders/gbuffer.vert", ShaderKind.VertexShader);
        byte[] gbufferFrag = compiler.LoadShaderFromFile("Assets/Shaders/gbuffer.frag", ShaderKind.FragmentShader);
        byte[] textVert = compiler.LoadShaderFromFile("Assets/Shaders/text.vert", ShaderKind.VertexShader);
        byte[] textFrag = compiler.LoadShaderFromFile("Assets/Shaders/text.frag", ShaderKind.FragmentShader);
        byte[] deferredVert = compiler.LoadShaderFromFile("Assets/Shaders/deferred_lighting.vert", ShaderKind.VertexShader);
        byte[] deferredFrag = compiler.LoadShaderFromFile("Assets/Shaders/deferred_lighting.frag", ShaderKind.FragmentShader);

        Format[] gBufferFormats = { Format.R8G8B8A8Unorm, Format.R8G8B8A8Unorm, Format.R8G8B8A8Unorm };

        GBufferPipelineBuilder = FoxPipelineFactory.CreateGBufferPipeline(
            _vulkan.Vk, _vulkan.Device, gbufferVert, gbufferFrag, depthFormat, gBufferFormats,
            new[] { gBufferMaterialLayout, gBufferSkinningLayout }
        );

        TextPipelineBuilder = FoxPipelineFactory.Create3DTextPipeline(
            _vulkan.Vk, _vulkan.Device, textVert, textFrag, depthFormat, gBufferFormats,
            new[] { gBufferMaterialLayout }
        );

        DeferredLightingPipelineBuilder = FoxPipelineFactory.CreateDeferredLightingPipeline(
            _vulkan.Vk, _vulkan.Device, deferredVert, deferredFrag, colorFormat,
            new[] { deferredSet0Layout, shadowSet1Layout }
        );
    }

    public void Dispose()
    {
        _vulkan?.Dispose();
    }
}
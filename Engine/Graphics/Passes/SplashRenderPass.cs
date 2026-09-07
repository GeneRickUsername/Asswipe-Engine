using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics.Passes;

public class SplashRenderPass : IDisposable
{
    private readonly VulkanContext _vulkan;
    private readonly VulkanBufferManager _bufferManager;

    public VulkanSplashFontRenderer FontRenderer { get; private set; }
    public VulkanPipelineBuilder PipelineBuilder { get; private set; }
    public DescriptorSetLayout DescriptorSetLayout { get; private set; }
    public DescriptorSet DescriptorSet { get; private set; }

    public SplashRenderPass(VulkanContext vulkan, VulkanBufferManager bufferManager)
    {
        _vulkan = vulkan;
        _bufferManager = bufferManager;
    }

    public unsafe void Initialize(Format swapchainFormat, string fontPath, float fontSize)
    {
        FontRenderer = new VulkanSplashFontRenderer(
            _vulkan.Vk, _vulkan.Device, _vulkan.PhysicalDevice, _bufferManager, fontPath, fontSize
        );

        // 1. Descriptor Set Layout
        DescriptorSetLayoutBinding binding = new()
        {
            Binding = 0,
            DescriptorType = DescriptorType.CombinedImageSampler,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.FragmentBit
        };

        DescriptorSetLayoutCreateInfo layoutInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 1,
            PBindings = &binding
        };

        _vulkan.Vk.CreateDescriptorSetLayout(_vulkan.Device, &layoutInfo, null, out var setLayout);
        DescriptorSetLayout = setLayout;

        // 2. Allocate & Write Descriptor Set
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _vulkan.DescriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &setLayout
        };

        DescriptorSet descriptorSet = default;
        if (_vulkan.Vk.AllocateDescriptorSets(_vulkan.Device, &allocInfo, &descriptorSet) != Result.Success)
        {
            throw new Exception("[SplashRenderPass] Failed to allocate descriptor set.");
        }
        DescriptorSet = descriptorSet;

        DescriptorImageInfo imageInfo = new()
        {
            Sampler = FontRenderer.FontSampler,
            ImageView = FontRenderer.FontImageView,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = DescriptorSet,
            DstBinding = 0,
            DstArrayElement = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfo
        };

        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);

        // 3. Compile Shaders & Create Pipeline
        using var compiler = new RuntimeShaderCompiler();
        byte[] vertShader = compiler.LoadShaderFromFile("Assets/Shaders/splash_text.vert", ShaderKind.VertexShader);
        byte[] fragShader = compiler.LoadShaderFromFile("Assets/Shaders/splash_text.frag", ShaderKind.FragmentShader);

        PipelineBuilder = FoxPipelineFactory.CreateSplashTextPipeline(
            _vulkan.Vk, _vulkan.Device, vertShader, fragShader, swapchainFormat,
            new[] { DescriptorSetLayout }
        );
    }

    public unsafe void Draw(WindowTarget target, string message, float progressPercent = 0.0f)
    {
        var swapchain = target.Swapchain;
        if (!swapchain.BeginFrame(out CommandBuffer cmd)) return;

        Viewport viewport = new() { Width = swapchain.Extent.Width, Height = swapchain.Extent.Height, MinDepth = 0.0f, MaxDepth = 1.0f };
        _vulkan.Vk.CmdSetViewport(cmd, 0, 1, &viewport);

        Rect2D scissor = new() { Extent = swapchain.Extent };
        _vulkan.Vk.CmdSetScissor(cmd, 0, 1, &scissor);

        VulkanBarrierHelper.TransitionImageLayout(
            _vulkan.Vk, cmd,
            swapchain.SwapchainImages[swapchain.ImageIndex],
            ImageLayout.Undefined,
            ImageLayout.ColorAttachmentOptimal
        );

        RenderingAttachmentInfo colorAttachment = new()
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = swapchain.SwapchainImageViews[swapchain.ImageIndex],
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { Color = new ClearColorValue(0.05f, 0.05f, 0.08f, 1.0f) }
        };

        RenderingInfo passInfo = new()
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D { Extent = swapchain.Extent },
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorAttachment
        };

        _vulkan.Vk.CmdBeginRendering(cmd, &passInfo);
        _vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, PipelineBuilder.Pipeline);

        var set = DescriptorSet;
        _vulkan.Vk.CmdBindDescriptorSets(
            cmd,
            PipelineBindPoint.Graphics,
            PipelineBuilder.PipelineLayout,
            0,
            1,
            &set,
            0,
            null
        );

        uint indexCount = FontRenderer.BuildTextGeometry(message, swapchain.Extent.Width, swapchain.Extent.Height, progressPercent);
        if (indexCount > 0)
        {
            var vertexBuffer = FontRenderer.VertexBuffer;
            ulong offset = 0;
            _vulkan.Vk.CmdBindVertexBuffers(cmd, 0, 1, &vertexBuffer, &offset);
            _vulkan.Vk.CmdDraw(cmd, indexCount, 1, 0, 0);
        }

        _vulkan.Vk.CmdEndRendering(cmd);

        VulkanBarrierHelper.TransitionImageLayout(
            _vulkan.Vk, cmd,
            swapchain.SwapchainImages[swapchain.ImageIndex],
            ImageLayout.ColorAttachmentOptimal,
            ImageLayout.PresentSrcKhr
        );

        swapchain.EndFrame(cmd);
    }

    public unsafe void Dispose()
    {
        FontRenderer?.Dispose();
        if (DescriptorSetLayout.Handle != 0)
        {
            _vulkan.Vk.DestroyDescriptorSetLayout(_vulkan.Device, DescriptorSetLayout, null);
        }
    }
}
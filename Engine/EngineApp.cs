using System.Numerics;
using Asswipe.Engine;
using Asswipe.Engine.Components;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Systems;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

namespace Asswipe.Engine;

public abstract class EngineApp : IDisposable
{
    protected IWindow Window { get; }
    protected VulkanContext Vulkan { get; private set; } = null!;
    protected WindowTarget PrimaryTarget { get; private set; } = null!;
    protected VulkanDepthTarget DepthTarget { get; private set; } = null!;
    protected VulkanMeshManager MeshManager { get; private set; } = null!;
    protected VulkanPipelineBuilder StandardPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder TextPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder GBufferPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder DeferredLightingPipelineBuilder { get; private set; } = null!;
    protected Core Core { get; private set; } = null!;
    protected IInputContext InputContext { get; private set; } = null!;

    public EngineApp(string title = "Asswipe Engine", int width = 1280, int height = 720)
    {
        var options = WindowOptions.DefaultVulkan;
        options.Size = new Vector2D<int>(width, height);
        options.Title = title;

        Window = Silk.NET.Windowing.Window.Create(options);

        Window.Load += InternalLoad;
        Window.Update += InternalUpdate;
        Window.Render += InternalRender;
        Window.Closing += InternalClosing;
    }

    public void Run() => Window.Run();

    private void InternalLoad()
    {
        Vulkan = new VulkanContext(Window.Title, Window);
        PrimaryTarget = Vulkan.Targets[0];

        InputContext = Window.CreateInput();
        Input.RegisterWindow(InputContext);

        PrimaryTarget.Swapchain.OnSwapchainResized += RecreateDepthTarget;
        Window.FramebufferResize += OnFramebufferResize;

        MeshManager = new VulkanMeshManager(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice);
        Core = new Core(Vulkan.Vk, MeshManager, "Assets/Prototypes");

        using var compiler = new RuntimeShaderCompiler();

        byte[] vertSpirv = compiler.LoadShaderFromFile("Assets/Shaders/shader.vert", ShaderKind.VertexShader);
        byte[] fragSpirv = compiler.LoadShaderFromFile("Assets/Shaders/shader.frag", ShaderKind.FragmentShader);

        byte[] textVertSpirv = compiler.LoadShaderFromFile("Assets/Shaders/text.vert", ShaderKind.VertexShader);
        byte[] textFragSpirv = compiler.LoadShaderFromFile("Assets/Shaders/text.frag", ShaderKind.FragmentShader);

        byte[] gbufferVertSpirv = compiler.LoadShaderFromFile("Assets/Shaders/gbuffer.vert", ShaderKind.VertexShader);
        byte[] gbufferFragSpirv = compiler.LoadShaderFromFile("Assets/Shaders/gbuffer.frag", ShaderKind.FragmentShader);

        byte[] deferredVertSpirv = compiler.LoadShaderFromFile("Assets/Shaders/deferred_lighting.vert", ShaderKind.VertexShader);
        byte[] deferredFragSpirv = compiler.LoadShaderFromFile("Assets/Shaders/deferred_lighting.frag", ShaderKind.FragmentShader);

        Format colorFormat = PrimaryTarget.Swapchain.ImageFormat;
        Format depthFormat = Vulkan.FindDepthFormat();

        StandardPipelineBuilder = PipelineFactory.CreateStandard3DPipeline(
            Vulkan.Vk, Vulkan.Device, vertSpirv, fragSpirv, colorFormat, depthFormat
        );

        TextPipelineBuilder = PipelineFactory.Create3DTextPipeline(
            Vulkan.Vk, Vulkan.Device, textVertSpirv, textFragSpirv, colorFormat, depthFormat
        );

        GBufferPipelineBuilder = PipelineFactory.CreateGBufferPipeline(
            Vulkan.Vk, Vulkan.Device, gbufferVertSpirv, gbufferFragSpirv, depthFormat
        );

        DeferredLightingPipelineBuilder = PipelineFactory.CreateDeferredLightingPipeline(
            Vulkan.Vk, Vulkan.Device, deferredVertSpirv, deferredFragSpirv, colorFormat
        );

        DepthTarget = new VulkanDepthTarget(
            Vulkan.Vk,
            Vulkan.Device,
            Vulkan.PhysicalDevice,
            PrimaryTarget.Swapchain.Extent,
            depthFormat
        );

        OnStartup();
    }

    private void InternalUpdate(double deltaTime)
    {
        float dt = (float)deltaTime;
        OnUpdate(dt);
        Input.Update();
    }

    private unsafe void InternalRender(double deltaTime)
    {
        if (Window.FramebufferSize.X == 0 || Window.FramebufferSize.Y == 0) return;

        var swapchain = PrimaryTarget.Swapchain;

        if (!swapchain.BeginFrame(out CommandBuffer cmd)) return;

        // 1. Transition to ColorAttachment
        TransitionImageLayout(cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        TransitionImageLayout(cmd, DepthTarget.Image, ImageLayout.Undefined, ImageLayout.DepthAttachmentOptimal, ImageAspectFlags.DepthBit);

        // 2. Set Dynamic States
        Viewport viewport = new Viewport { X = 0, Y = 0, Width = swapchain.Extent.Width, Height = swapchain.Extent.Height, MinDepth = 0.0f, MaxDepth = 1.0f };
        Vulkan.Vk.CmdSetViewport(cmd, 0, 1, &viewport);

        Rect2D scissor = new Rect2D { Extent = swapchain.Extent };
        Vulkan.Vk.CmdSetScissor(cmd, 0, 1, &scissor);

        // 3. Begin Dynamic Rendering
        RenderingAttachmentInfo colorAttachment = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = swapchain.SwapchainImageViews[swapchain.ImageIndex],
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { Color = new ClearColorValue(0.1f, 0.1f, 0.12f, 1.0f) }
        };

        RenderingAttachmentInfo depthAttachment = new()
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = DepthTarget.ImageView,
            ImageLayout = ImageLayout.DepthAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,      // Clear depth at the start of frame
            StoreOp = AttachmentStoreOp.DontCare,  // We don't need to read depth after rendering
            ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) } // 1.0 = Far plane in Vulkan
        };

        RenderingInfo renderingInfo = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D { Extent = swapchain.Extent },
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorAttachment,
            PDepthAttachment = &depthAttachment
        };

        Vulkan.Vk.CmdBeginRendering(cmd, &renderingInfo);

        // 5. Calculate Projection with Vulkan Y-flip
        float viewportWidth = swapchain.Extent.Width;
        float viewportHeight = swapchain.Extent.Height;

        float aspectRatio = viewportWidth / viewportHeight;
        Matrix4x4 view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4f, aspectRatio, 0.1f, 100f);
        proj.M22 *= -1; // Correct Vulkan clip space Y orientation

        Core.World.Set(new RenderFrameContextComponent
        {
            CommandBuffer = cmd,
            MeshPipeline = StandardPipelineBuilder.Pipeline,
            MeshPipelineLayout = StandardPipelineBuilder.PipelineLayout,
            TextPipeline = TextPipelineBuilder.Pipeline,
            TextPipelineLayout = TextPipelineBuilder.PipelineLayout,
            ViewProjectionMatrix = view * proj,
            ViewportHeight = (int)viewportHeight,
            ViewportWidth = (int)viewportWidth,
        });

        // 6. Execute Flecs Systems (VulkanRenderSystem draws meshes here)
        Core.Tick((float)deltaTime);

        Vulkan.Vk.CmdEndRendering(cmd);

        // 7. Transition to Present
        TransitionImageLayout(cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr);

        swapchain.EndFrame(cmd);
    }

    private unsafe void TransitionImageLayout(CommandBuffer cmd, Image image, ImageLayout oldLayout, ImageLayout newLayout, ImageAspectFlags aspectMask = ImageAspectFlags.ColorBit)
    {
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = aspectMask,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 1
            }
        };

        PipelineStageFlags sourceStage;
        PipelineStageFlags destinationStage;

        // Undefined -> Color Attachment
        if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.ColorAttachmentOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.None;
            barrier.DstAccessMask = AccessFlags.ColorAttachmentWriteBit;
            sourceStage = PipelineStageFlags.TopOfPipeBit;
            destinationStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        // Color Attachment -> Swapchain Present
        else if (oldLayout == ImageLayout.ColorAttachmentOptimal && newLayout == ImageLayout.PresentSrcKhr)
        {
            barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.None;
            sourceStage = PipelineStageFlags.ColorAttachmentOutputBit;
            destinationStage = PipelineStageFlags.BottomOfPipeBit;
        }
        // Undefined/Any -> Depth Attachment
        else if (newLayout == ImageLayout.DepthAttachmentOptimal || newLayout == ImageLayout.DepthStencilAttachmentOptimal)
        {
            barrier.SrcAccessMask = oldLayout switch
            {
                ImageLayout.DepthAttachmentOptimal => AccessFlags.DepthStencilAttachmentWriteBit,
                _ => AccessFlags.None
            };

            barrier.DstAccessMask = AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit;

            sourceStage = oldLayout switch
            {
                ImageLayout.Undefined => PipelineStageFlags.TopOfPipeBit,
                _ => PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit
            };

            destinationStage = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;

            // Auto-fix aspect mask if caller omitted DepthBit
            if (!aspectMask.HasFlag(ImageAspectFlags.DepthBit))
            {
                barrier.SubresourceRange.AspectMask = ImageAspectFlags.DepthBit;
            }
        }
        else
        {
            throw new InvalidOperationException($"[Vulkan] Unsupported layout transition: {oldLayout} -> {newLayout}");
        }

        Vulkan.Vk.CmdPipelineBarrier(cmd, sourceStage, destinationStage, 0, 0, null, 0, null, 1, &barrier);
    }

    private void RecreateDepthTarget(Extent2D extent)
    {
        // Clean up existing depth target before creating a new one matching the swapchain extent
        DepthTarget?.Dispose();

        DepthTarget = new VulkanDepthTarget(
            Vulkan.Vk,
            Vulkan.Device,
            Vulkan.PhysicalDevice,
            extent,
            Vulkan.FindDepthFormat()
        );
    }

    private void OnFramebufferResize(Vector2D<int> newSize)
    {
        if (newSize.X > 0 && newSize.Y > 0)
        {
            PrimaryTarget.Swapchain.IsSizeDirty = true;
        }
    }

    private void InternalClosing()
    {
        unsafe { Vulkan.Vk.DeviceWaitIdle(Vulkan.Device); }

        OnShutdown();

        // Unsubscribe from resize events
        StandardPipelineBuilder?.Dispose();
        TextPipelineBuilder?.Dispose();
        GBufferPipelineBuilder?.Dispose();
        DeferredLightingPipelineBuilder?.Dispose();

        PrimaryTarget.Swapchain.OnSwapchainResized -= RecreateDepthTarget;
        Window.FramebufferResize -= OnFramebufferResize;

        DepthTarget?.Dispose();
        InputContext.Dispose();
        MeshManager.Dispose();
        Core.Dispose();
        Vulkan.Dispose();
    }

    protected virtual void OnStartup() { }
    protected virtual void OnUpdate(float deltaTime) { }
    protected virtual void OnShutdown() { }

    public void Dispose() => Window.Dispose();
}
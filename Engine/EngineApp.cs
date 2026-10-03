using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Passes;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Asswipe.Engine.Physics;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

namespace Asswipe.Engine;

public abstract class EngineApp : EngineClass, IDisposable
{
    public IWindow Window { get; }
    public VulkanContext Vulkan { get; private set; } = null!;
    public WindowTarget PrimaryTarget { get; private set; } = null!;
    public VulkanMeshManager MeshManager { get; private set; } = null!;
    public VulkanMaterialManager MaterialManager { get; private set; } = null!;
    public VulkanTextureManager TextureManager { get; private set; } = null!;
    public VulkanBufferManager BufferManager { get; private set; } = null!;
    public SceneRayTracingManager SceneRayTracingManager { get; private set; } = null!;
    public VulkanPipelineManager PipelineManager { get; private set; } = null!;

    // Render Passes
    public GBufferRenderPass GBufferPass { get; private set; } = null!;
    public DeferredRenderPass DeferredPass { get; private set; } = null!;
    public ShadowRenderPass ShadowPass { get; private set; } = null!;
    public SplashRenderPass SplashPass { get; private set; } = null!;

    // Descriptor Layouts
    public DescriptorSetLayout DeferredSet0Layout { get; private set; }
    public DescriptorSetLayout GBufferMaterialSet0Layout { get; private set; }
    public DescriptorSetLayout GBufferSkinningSet1Layout { get; private set; }
    public DescriptorSetLayout ShadowSet1Layout { get; private set; }

    public PhysicsContext PhysicsContext { get; private set; } = null!;
    public Core Core { get; private set; } = null!;
    public IInputContext InputContext { get; private set; } = null!;

    private bool _isClosing = false;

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

    public void Run()
    {
        Window.Run();
        Shutdown();
    }

    private unsafe void InternalLoad()
    {
        Vulkan = new VulkanContext(Window.Title, Window);
        PrimaryTarget = Vulkan.Targets[0];
        InputContext = Window.CreateInput();
        Input.RegisterWindow(InputContext);

        BufferManager = new VulkanBufferManager(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice, Vulkan.CommandPool, Vulkan.GraphicsQueue);

        // Initialize Splash system early so splash calls work during loading
        SplashPass = new SplashRenderPass(Vulkan, BufferManager);
        SplashPass.Initialize(PrimaryTarget.Swapchain.ImageFormat, "Assets/Fonts/BlackOpsOne/BlackOpsOne-Regular.ttf", 28.0f);

        // --- DISPLAY LOADING STEP 1 ---
        DrawSplashText("Initializing Vulkan Context & Ray Tracing...", 0.1f);

        SceneRayTracingManager = new SceneRayTracingManager(Vulkan);

        DeferredSet0Layout = FoxPipelineFactory.CreateDeferredLightingDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        GBufferMaterialSet0Layout = FoxPipelineFactory.CreateGBufferMaterialDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        GBufferSkinningSet1Layout = FoxPipelineFactory.CreateSkinningDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        ShadowSet1Layout = FoxPipelineFactory.CreateShadowMapDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);

        // --- DISPLAY LOADING STEP 2 ---
        DrawSplashText("Allocating Render Passes & Buffers...", 0.4f);

        DeferredPass = new DeferredRenderPass(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice);
        DeferredPass.InitializeDescriptors(DeferredSet0Layout);

        ShadowPass = new ShadowRenderPass(Vulkan.Vk, Vulkan.Device, Vulkan.DescriptorPool);
        ShadowPass.InitializeDescriptors(ShadowSet1Layout, PrimaryTarget.Swapchain.MaxFramesInFlight);

        MeshManager = new VulkanMeshManager(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice, SceneRayTracingManager.KhrAccel, BufferManager);
        TextureManager = new VulkanTextureManager(Vulkan);
        MaterialManager = new VulkanMaterialManager(Vulkan, BufferManager, TextureManager, GBufferMaterialSet0Layout, GBufferSkinningSet1Layout);

        GBufferPass = new GBufferRenderPass(Vulkan.Vk, Vulkan.Device, BufferManager, GBufferSkinningSet1Layout);

        // --- DISPLAY LOADING STEP 3 ---
        DrawSplashText("Loading Engine Prototypes & Compiling Shaders...", 0.7f);

        Core = new Core(this, Vulkan.Vk, MeshManager, TextureManager, MaterialManager, "Assets/Prototypes");
        PhysicsContext = new PhysicsContext();

        PipelineManager = new VulkanPipelineManager(Vulkan);
        PipelineManager.CompilePipelines(
            PrimaryTarget.Swapchain.ImageFormat,
            Vulkan.FindDepthFormat(),
            GBufferMaterialSet0Layout,
            GBufferSkinningSet1Layout,
            DeferredSet0Layout,
            ShadowSet1Layout
        );

        PrimaryTarget.Swapchain.OnSwapchainResized += OnSwapchainResized;
        Window.FramebufferResize += OnFramebufferResize;

        OnSwapchainResized(PrimaryTarget.Swapchain.Extent);

        // --- DISPLAY FINAL STEP ---
        DrawSplashText("Starting Engine...", 1.0f);

        OnStartup();
    }

    public void DrawSplashText(string message, float progressPercent = 0.0f)
    {
        SplashPass.Draw(PrimaryTarget, message, progressPercent);
    }

    private void InternalUpdate(double deltaTime)
    {
        if (_isClosing)
        {
            Window.Close();
            return;
        }

        //LogInfo($"Frame Time: {deltaTime * 1000.0} ms");
        float dt = (float)deltaTime;

        Core.World.Set(new PhysicsContextComponent { PhysicsContext = PhysicsContext });
        Core.TickUpdate(dt);

        OnUpdate(dt);
        Input.Update();
    }

    private unsafe void InternalRender(double deltaTime)
    {
        //LogInfo($"Render Time: {deltaTime * 1000.0} ms");
        if (Window.FramebufferSize.X == 0 || Window.FramebufferSize.Y == 0) return;

        var swapchain = PrimaryTarget.Swapchain;
        if (!swapchain.BeginFrame(out CommandBuffer cmd)) return;

        MeshManager.Tick();
        Viewport viewport = new() { Width = swapchain.Extent.Width, Height = swapchain.Extent.Height, MinDepth = 0.0f, MaxDepth = 1.0f };
        Vulkan.Vk.CmdSetViewport(cmd, 0, 1, &viewport);

        Rect2D scissor = new() { Extent = swapchain.Extent };
        Vulkan.Vk.CmdSetScissor(cmd, 0, 1, &scissor);

        SceneRayTracingManager.BuildAccelerationStructure(cmd, Core.World, BufferManager, Vulkan);
        ShadowPass.UpdateDescriptorSet(SceneRayTracingManager.Tlas, swapchain.CurrentFrame);

        ExecuteGBufferPass(cmd, (float)deltaTime);
        ExecuteTextPass(cmd, (float)deltaTime);
        ExecuteDeferredLightingPass(cmd);

        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr);
        swapchain.EndFrame(cmd);
    }

    private unsafe void ExecuteGBufferPass(CommandBuffer cmd, float deltaTime)
    {
        Format depthFormat = DeferredPass.DepthTarget.Format;
        ImageAspectFlags aspect = FoxPipelineFactory.GetDepthAspectFlags(depthFormat);

        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, DeferredPass.GBufferRT0.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, DeferredPass.GBufferRT1.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, DeferredPass.GBufferRT2.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, DeferredPass.DepthTarget.Image, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal, aspect);

        RenderingAttachmentInfo* attachments = stackalloc RenderingAttachmentInfo[3];
        ClearValue clearValue = new() { Color = new ClearColorValue(0f, 0f, 0f, 0f) };

        attachments[0] = CreateAttachmentInfo(DeferredPass.GBufferRT0.ImageView, ImageLayout.ColorAttachmentOptimal, clearValue);
        attachments[1] = CreateAttachmentInfo(DeferredPass.GBufferRT1.ImageView, ImageLayout.ColorAttachmentOptimal, clearValue);
        attachments[2] = CreateAttachmentInfo(DeferredPass.GBufferRT2.ImageView, ImageLayout.ColorAttachmentOptimal, clearValue);

        RenderingAttachmentInfo depthAttachment = new()
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = DeferredPass.DepthTarget.ImageView,
            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
        };

        RenderingInfo passInfo = new()
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D { Extent = PrimaryTarget.Swapchain.Extent },
            LayerCount = 1,
            ColorAttachmentCount = 3,
            PColorAttachments = attachments,
            PDepthAttachment = &depthAttachment
        };

        Vulkan.Vk.CmdBeginRendering(cmd, &passInfo);
        BufferManager.UpdateCounts(0, 0);
        if (!Core.World.Has<RenderFrameContextComponent>())
            Core.World.Set(new RenderFrameContextComponent());

        ref var frameCtx = ref Core.World.GetMut<RenderFrameContextComponent>();
        frameCtx.CommandBuffer = cmd;
        frameCtx.MeshPipeline = PipelineManager.GBufferPipelineBuilder.Pipeline;
        frameCtx.MeshPipelineLayout = PipelineManager.GBufferPipelineBuilder.PipelineLayout;
        frameCtx.TextPipeline = PipelineManager.TextPipelineBuilder.Pipeline;
        frameCtx.TextPipelineLayout = PipelineManager.TextPipelineBuilder.PipelineLayout;
        frameCtx.ViewportHeight = (int)PrimaryTarget.Swapchain.Extent.Height;
        frameCtx.ViewportWidth = (int)PrimaryTarget.Swapchain.Extent.Width;
        frameCtx.LightBufferContext = new LightBufferContext
        {
            HostProbesPtr = BufferManager.HostProbesPtr,
            HostLightsPtr = BufferManager.HostLightsPtr,
            MaxProbes = BufferManager.MaxProbes,
            MaxLights = BufferManager.MaxLights,
            ActiveProbeCount = 0,
            ActiveLightCount = 0
        };
        frameCtx.DeferredLightingPushConstants = new();

        Core.World.Set(new PhysicsContextComponent
        {
            PhysicsContext = PhysicsContext,
        });

        Core.TickRender(deltaTime);
        BufferManager.UpdateCounts(frameCtx.LightBufferContext.ActiveProbeCount, frameCtx.LightBufferContext.ActiveLightCount);
        Vulkan.Vk.CmdEndRendering(cmd);
    }

    private unsafe void ExecuteTextPass(CommandBuffer cmd, float deltaTime)
    {
        RenderingAttachmentInfo* attachments = stackalloc RenderingAttachmentInfo[3];
        attachments[0] = CreateAttachmentInfo(DeferredPass.GBufferRT0.ImageView, ImageLayout.ColorAttachmentOptimal, AttachmentLoadOp.Load);
        attachments[1] = CreateAttachmentInfo(DeferredPass.GBufferRT1.ImageView, ImageLayout.ColorAttachmentOptimal, AttachmentLoadOp.Load);
        attachments[2] = CreateAttachmentInfo(DeferredPass.GBufferRT2.ImageView, ImageLayout.ColorAttachmentOptimal, AttachmentLoadOp.Load);

        RenderingAttachmentInfo depthAttachment = new()
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = DeferredPass.DepthTarget.ImageView,
            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Load,
            StoreOp = AttachmentStoreOp.Store
        };

        RenderingInfo passInfo = new()
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D { Extent = PrimaryTarget.Swapchain.Extent },
            LayerCount = 1,
            ColorAttachmentCount = 3,
            PColorAttachments = attachments,
            PDepthAttachment = &depthAttachment
        };

        Vulkan.Vk.CmdBeginRendering(cmd, &passInfo);
        Vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, PipelineManager.TextPipelineBuilder.Pipeline);
        Vulkan.Vk.CmdEndRendering(cmd);
    }

    private unsafe void ExecuteDeferredLightingPass(CommandBuffer cmd)
    {
        var swapchain = PrimaryTarget.Swapchain;
        ImageAspectFlags aspect = FoxPipelineFactory.GetDepthAspectFlags(DeferredPass.DepthTarget.Format);

        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, DeferredPass.GBufferRT0.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, DeferredPass.GBufferRT1.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, DeferredPass.GBufferRT2.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, DeferredPass.DepthTarget.Image, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, aspect);
        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);

        RenderingAttachmentInfo lightingAttachment = CreateAttachmentInfo(
            swapchain.SwapchainImageViews[swapchain.ImageIndex],
            ImageLayout.ColorAttachmentOptimal,
            new ClearValue { Color = new ClearColorValue(0f, 0f, 0f, 1f) }
        );

        RenderingInfo passInfo = new()
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D { Extent = swapchain.Extent },
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &lightingAttachment
        };

        Vulkan.Vk.CmdBeginRendering(cmd, &passInfo);
        Vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, PipelineManager.DeferredLightingPipelineBuilder.Pipeline);

        DescriptorSet* sets = stackalloc DescriptorSet[2];
        sets[0] = DeferredPass.DescriptorSet;
        sets[1] = ShadowPass.ShadowDescriptorSets[swapchain.CurrentFrame];

        Vulkan.Vk.CmdBindDescriptorSets(
            cmd,
            PipelineBindPoint.Graphics,
            PipelineManager.DeferredLightingPipelineBuilder.PipelineLayout,
            0,
            2,
            sets,
            0,
            null
        );

        ref var frameCtx = ref Core.World.GetMut<RenderFrameContextComponent>();

        fixed (DeferredLightingPushConstants* pushData = &frameCtx.DeferredLightingPushConstants)
        {
            Vulkan.Vk.CmdPushConstants(
                cmd,
                PipelineManager.DeferredLightingPipelineBuilder.PipelineLayout,
                ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                0,
                (uint)sizeof(DeferredLightingPushConstants),
                pushData
            );
        }

        Vulkan.Vk.CmdDraw(cmd, 3, 1, 0, 0);
        Vulkan.Vk.CmdEndRendering(cmd);
    }

    private RenderingAttachmentInfo CreateAttachmentInfo(ImageView view, ImageLayout layout, ClearValue clear)
        => new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = clear };

    private RenderingAttachmentInfo CreateAttachmentInfo(ImageView view, ImageLayout layout, AttachmentLoadOp loadOp)
        => new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = loadOp, StoreOp = AttachmentStoreOp.Store };

    private void OnSwapchainResized(Extent2D extent) => DeferredPass.ResizeTargets(extent, Vulkan.FindDepthFormat(), BufferManager.ProbeBuffer, BufferManager.LightBuffer, BufferManager.LightBufferSize, BufferManager.CountsBuffer, BufferManager.CountsBufferSize);

    private void OnFramebufferResize(Vector2D<int> size) => PrimaryTarget.Swapchain.IsSizeDirty = true;

    private void InternalClosing()
    {
        _isClosing = true;
        Vulkan.Vk.DeviceWaitIdle(Vulkan.Device);
    }

    private unsafe void Shutdown()
    {
        Vulkan.Vk.DeviceWaitIdle(Vulkan.Device);
        OnShutdown();

        SplashPass.Dispose();
        DeferredPass.Dispose();
        ShadowPass.Dispose();

        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, DeferredSet0Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, GBufferMaterialSet0Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, GBufferSkinningSet1Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, ShadowSet1Layout, null);

        PipelineManager.Dispose();
        SceneRayTracingManager.Dispose();
        InputContext.Dispose();
        MeshManager.Dispose();
        MaterialManager.Dispose();
        TextureManager.Dispose();
        BufferManager.Dispose();
        Core.Dispose();
        Vulkan.Dispose();
    }

    protected virtual void OnStartup() { }
    protected virtual void OnUpdate(float deltaTime) { }
    protected virtual void OnShutdown() { }
    public void Dispose() => Window.Dispose();
}
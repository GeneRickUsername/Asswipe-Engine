using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Graphics.Passes;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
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

        SceneRayTracingManager = new SceneRayTracingManager(Vulkan);
        MeshManager = new VulkanMeshManager(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice, SceneRayTracingManager.KhrAccel, BufferManager);
        SceneRayTracingManager.Initialize(MeshManager);
        TextureManager = new VulkanTextureManager(Vulkan);
        MaterialManager = new VulkanMaterialManager(Vulkan, BufferManager, TextureManager, GBufferMaterialSet0Layout, GBufferSkinningSet1Layout);

        GBufferPass = new GBufferRenderPass(Vulkan.Vk, Vulkan.Device, BufferManager, GBufferSkinningSet1Layout);

        DrawSplashText("Compiling Shaders...", 0.7f);

        PipelineManager = new VulkanPipelineManager(Vulkan);

        // --- DISPLAY LOADING STEP 3 ---
        DrawSplashText("Loading Engine Prototypes...", 0.7f);

        Core = new Core(this, Vulkan.Vk, MeshManager, TextureManager, MaterialManager, "Assets/Prototypes");

        PrimaryTarget.Swapchain.OnSwapchainResized += OnSwapchainResized;
        Window.FramebufferResize += OnFramebufferResize;

        OnSwapchainResized(PrimaryTarget.Swapchain.Extent);

        // =========================================================================
        // REGISTER ALL CORE INSTANCES INTO IOCMANAGER
        // =========================================================================
        IoCManager.Register(this);
        IoCManager.Register(Vulkan);
        IoCManager.Register(BufferManager);
        IoCManager.Register(MeshManager);
        IoCManager.Register(MaterialManager);
        IoCManager.Register(TextureManager);
        IoCManager.Register(SceneRayTracingManager);
        IoCManager.Register(PipelineManager);
        IoCManager.Register(GBufferPass);
        IoCManager.Register(DeferredPass);
        IoCManager.Register(ShadowPass);
        IoCManager.Register(SplashPass);
        IoCManager.Register(Core);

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

        // Setup global frame context once per frame
        if (!Core.World.Has<RenderFrameContextComponent>())
            Core.World.Set(new RenderFrameContextComponent());

        ref var frameCtx = ref Core.World.GetMut<RenderFrameContextComponent>();
        frameCtx.CommandBuffer = cmd;
        frameCtx.ViewportHeight = (int)swapchain.Extent.Height;
        frameCtx.ViewportWidth = (int)swapchain.Extent.Width;
        frameCtx.GlobalInstanceOffset = 0;
        frameCtx.LightBufferContext = new LightBufferContext
        {
            HostProbesPtr = BufferManager.HostProbesPtr,
            HostLightsPtr = BufferManager.HostLightsPtr,
            MaxProbes = BufferManager.MaxProbes,
            MaxLights = BufferManager.MaxLights,
            ActiveProbeCount = 0,
            ActiveLightCount = 0
        };

        BufferManager.UpdateCounts(0, 0);

        Core.TickRender((float)deltaTime);

        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr);
        swapchain.EndFrame(cmd);
    }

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
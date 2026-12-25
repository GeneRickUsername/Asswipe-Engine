using System.Diagnostics;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Graphics.Ocean;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.UI;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Client.Services;
using Asswipe.Shared.Engine;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Engine;

public abstract class EngineApp : EngineClass, IDisposable
{
    public VulkanContext Vulkan { get; private set; } = null!;
    public VulkanMeshManager MeshManager { get; private set; } = null!;
    public VulkanMaterialManager MaterialManager { get; private set; } = null!;
    public VulkanTextureManager TextureManager { get; private set; } = null!;
    public VulkanBufferManager BufferManager { get; private set; } = null!;
    public SceneRayTracingManager SceneRayTracingManager { get; private set; } = null!;
    public VulkanPipelineManager PipelineManager { get; private set; } = null!;

    // Render Passes
    public GBufferRenderPass GBufferPass { get; private set; } = null!;
    public ParticleRenderPass ParticlePass { get; private set; } = null!;
    public PuddleRenderPass PuddlePass { get; private set; } = null!;
    public WormholePass Wormholes { get; private set; } = null!;
    public BodyDamageTextures BodyDamage { get; private set; } = null!;
    public SurfaceLightingLut SurfaceLighting { get; private set; } = null!;
    public DeferredRenderPass DeferredPass { get; private set; } = null!;
    public LightClusterGrid LightClusters { get; private set; } = null!;
    public BounceLightPass BounceLight { get; private set; } = null!;
    public EffectViewBuffer EffectView { get; private set; } = null!;
    public LitScene LitScene { get; private set; } = null!;
    public ReflectionPass Reflections { get; private set; } = null!;
    public GlassPass Glass { get; private set; } = null!;
    public SeaThroughPass SeaThrough { get; private set; } = null!;
    public PictureEffectsPass PictureEffects { get; private set; } = null!;
    public GpuTimers GpuTimers { get; private set; } = null!;
    public AtmospherePass Atmosphere { get; private set; } = null!;
    public BloodFlowPass BloodFlow { get; private set; } = null!;
    public ShadowRenderPass ShadowPass { get; private set; } = null!;

    // Descriptor Layouts
    public DescriptorSetLayout DeferredSet0Layout { get; private set; }
    public DescriptorSetLayout GBufferMaterialSet0Layout { get; private set; }
    public DescriptorSetLayout GBufferSkinningSet1Layout { get; private set; }
    public DescriptorSetLayout ShadowSet1Layout { get; private set; }
    public DescriptorSetLayout GBufferSurfaceMaterialSet2Layout { get; private set; }

    // UI
    public FontManager FontManager { get; private set; } = null!;
    public UiRenderer UiRenderer { get; private set; } = null!;
    public ClientNetworkManager Network { get; private set; } = null!;

    public Core Core { get; private set; } = null!;
    public GameWindow Window { get; private set; } = null!;

    private bool _isClosing = false;
    private readonly int _width;
    private readonly int _height;
    private readonly string _title;

    public EngineApp(int width, int height, string title = "Asswipe Engine")
    {
        _title = title;
        _width = width;
        _height = height;
    }

    public void InitializeAndRun()
    {
        try
        {
            InternalLoad();

            Stopwatch stopwatch = Stopwatch.StartNew();
            Stopwatch logicStopwatch = new();
            Stopwatch renderStopwatch = new();

            long previousTicks = stopwatch.ElapsedTicks;
            double frequency = Stopwatch.Frequency;

            // GLFW-style main loop: poll events -> update -> render/present
            while (!_isClosing && !Window.ShouldClose)
            {
                Input.BeginFrame();
                Window.PollEvents();
                Input.EndPoll();

                long currentTicks = stopwatch.ElapsedTicks;
                long deltaTicks = currentTicks - previousTicks;
                previousTicks = currentTicks;

                // Calculate precise delta time in seconds
                float dt = (float)(deltaTicks / frequency);

                // Prevent huge delta time spikes if execution pauses/breakpoints hit
                if (dt > 0.1f) dt = 0.016f;

                // --- 1. MEASURE INDEPENDENT LOGIC LOOP TIME ---
                logicStopwatch.Restart();
                InternalUpdate(dt);
                logicStopwatch.Stop();
                TimeSpan logicElapsedTime = logicStopwatch.Elapsed;

                // --- 2. MEASURE INDEPENDENT RENDER LOOP TIME ---
                renderStopwatch.Restart();
                InternalRender(dt);
                renderStopwatch.Stop();
                TimeSpan renderElapsedTime = renderStopwatch.Elapsed;

                // Optional: Expose these via your metrics class if desired
                EngineMetrics.LogicTime = logicElapsedTime;
                EngineMetrics.RenderTime = renderElapsedTime;

                // Close the profiler frame (logic + render CPU time, excluding the frame-cap sleep)
                Core.SystemRegistry.Profiler.EndFrame(logicElapsedTime.TotalMilliseconds + renderElapsedTime.TotalMilliseconds);

                // Frame throttling / CPU yield
                long elapsedPerFrame = stopwatch.ElapsedTicks - currentTicks;
                long targetTicksPerFrame = (long)(frequency / 60.0); // Target ~60 FPS cap

                if (elapsedPerFrame < targetTicksPerFrame)
                {
                    int sleepMs = (int)((targetTicksPerFrame - elapsedPerFrame) * 1000 / frequency);
                    if (sleepMs > 1)
                    {
                        Thread.Sleep(sleepMs - 1);
                    }
                }
            }

            Shutdown();
        }
        catch (Exception ex)
        {
            LogError($"[Engine Crash] Full Exception Details:\n{ex}");
            if (System.Diagnostics.Debugger.IsAttached)
                System.Diagnostics.Debugger.Break();
            throw;
        }
    }

    private unsafe void InternalLoad()
    {
        // Create the GLFW window first; Vulkan builds its surface from it
        Window = new GameWindow(_width, _height, _title);
        Window.Initialize();
        Window.FramebufferResized += OnFramebufferResized;

        var framebuffer = Window.FramebufferSize;
        Vulkan = new VulkanContext(_title, Window, (uint)Math.Max(framebuffer.X, 1), (uint)Math.Max(framebuffer.Y, 1));

        BufferManager = new VulkanBufferManager();

        DeferredSet0Layout = FoxPipelineFactory.CreateDeferredLightingDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        GBufferMaterialSet0Layout = FoxPipelineFactory.CreateGBufferMaterialDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        GBufferSkinningSet1Layout = FoxPipelineFactory.CreateSkinningDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        ShadowSet1Layout = FoxPipelineFactory.CreateShadowMapDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        GBufferSurfaceMaterialSet2Layout = FoxPipelineFactory.CreateSurfaceMaterialDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);

        SceneRayTracingManager = new SceneRayTracingManager();
        MeshManager = new VulkanMeshManager();
        SceneRayTracingManager.Initialize(MeshManager);
        TextureManager = new VulkanTextureManager();
        MaterialManager = new VulkanMaterialManager();
        MaterialManager.Initialize(GBufferMaterialSet0Layout, GBufferSkinningSet1Layout);

        Core = new Core();
        PipelineManager = new VulkanPipelineManager();

        SurfaceLighting = new SurfaceLightingLut();
        SurfaceLighting.Initialize();
        LightClusters = new LightClusterGrid();
        LightClusters.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        GpuTimers = new GpuTimers();
        GpuTimers.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        BounceLight = new BounceLightPass();
        BounceLight.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        Atmosphere = new AtmospherePass();
        Atmosphere.Initialize();
        EffectView = new EffectViewBuffer();
        EffectView.Initialize();
        LitScene = new LitScene();
        Reflections = new ReflectionPass();
        Reflections.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        DeferredPass = new DeferredRenderPass();
        Glass = new GlassPass();
        Glass.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        SeaThrough = new SeaThroughPass();
        SeaThrough.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        DeferredPass.Initialize(DeferredSet0Layout);
        ShadowPass = new ShadowRenderPass();
        ShadowPass.Initialize(ShadowSet1Layout, Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        GBufferPass = new GBufferRenderPass();
        GBufferPass.Initialize(GBufferSkinningSet1Layout, Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        BodyDamage = new BodyDamageTextures();
        BodyDamage.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        BloodFlow = new BloodFlowPass();
        BloodFlow.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        BloodFlow.BindBones(GBufferPass.GlobalBoneSsbo, BodyDamage.StorageView);
        BodyDamage.LayerReset += BloodFlow.ResetLayer; // a layer changing hands wipes its running blood too
        MaterialManager.InitializeSurfaceMaterials(GBufferSurfaceMaterialSet2Layout, GBufferPass.MaterialSlotSsbo, BodyDamage.ImageView,
            BodyDamage.Sampler);
        ParticlePass = new ParticleRenderPass();
        ParticlePass.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        PuddlePass = new PuddleRenderPass();
        PuddlePass.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        Wormholes = new WormholePass();
        Wormholes.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);

        PictureEffects = new PictureEffectsPass();
        PictureEffects.Initialize();

        Core.Initialize();
        PipelineManager.CompileShaderPrototypes(PipelineManager);

        // Fonts (FontStashSharp) + widget renderer: must exist before systems register so [Dependency] resolves
        FontManager = new FontManager();
        UiRenderer = new UiRenderer();
        FontManager.Initialize();

        // LiteNetLib client (discovery + connection); pumped by ClientNetworkSystem
        Network = new ClientNetworkManager();

        Vulkan.PrimaryTarget.Swapchain.OnSwapchainResized += OnSwapchainResized;
        OnSwapchainResized(Vulkan.PrimaryTarget.Swapchain.Extent);

        Core.RegisterSystems();
        OnStartup();
    }

    private void InternalUpdate(float deltaTime)
    {
        if (_isClosing) return;

        Core.TickUpdate(deltaTime);
        OnUpdate(deltaTime);
    }

    private unsafe void InternalRender(float deltaTime)
    {
        // Minimized: GLFW reports a 0x0 framebuffer, nothing to present
        if (Window.FramebufferSize.X <= 0 || Window.FramebufferSize.Y <= 0) return;

        var swapchain = Vulkan.PrimaryTarget.Swapchain;
        if (!swapchain.BeginFrame(out CommandBuffer cmd)) return;

        Viewport viewport = new() { Width = swapchain.Extent.Width, Height = swapchain.Extent.Height, MinDepth = 0.0f, MaxDepth = 1.0f };
        Vulkan.Vk.CmdSetViewport(cmd, 0, 1, &viewport);

        Rect2D scissor = new() { Extent = swapchain.Extent };
        Vulkan.Vk.CmdSetScissor(cmd, 0, 1, &scissor);

        GpuTimers.Begin(cmd, swapchain.CurrentFrame);
        SceneRayTracingManager.BuildAccelerationStructure(cmd, Core.World, BufferManager, Vulkan);
        GpuTimers.Mark(cmd, "Scene for the rays");
        ShadowPass.UpdateDescriptorSet(swapchain.CurrentFrame);

        RenderFrameContext.CommandBuffer = cmd;
        RenderFrameContext.ViewportHeight = (int)swapchain.Extent.Height;
        RenderFrameContext.ViewportWidth = (int)swapchain.Extent.Width;
        RenderFrameContext.GlobalInstanceOffset = 0;
        RenderFrameContext.LightBufferContext = new LightBufferContext
        {
            HostLightsPtr = BufferManager.HostLightsPtr,
            MaxLights = BufferManager.MaxLights,
            ActiveLightCount = 0
        };

        BufferManager.UpdateCounts(0);

        Core.TickRender(deltaTime);

        // Screen-space overlays (widgets) composite on top of the lit swapchain image
        Core.TickOverlay(deltaTime);
        GpuTimers.Mark(cmd, "Menus and labels");

        swapchain.EndFrame(cmd);
        MeshManager.Tick();
        TextureManager.Tick();
    }

    private void OnSwapchainResized(Extent2D extent)
    {
        DeferredPass.ResizeTargets(extent, Vulkan.FindDepthFormat(), BufferManager.LightBuffer, BufferManager.LightBufferSize, BufferManager.CountsBuffer, BufferManager.CountsBufferSize);
        Reflections.Resize(DeferredPass);
        PictureEffects.Resize(DeferredPass);
    }

    /// <summary>GLFW framebuffer-size callback: resize the swapchain to match the framebuffer in pixels.</summary>
    private void OnFramebufferResized(Silk.NET.Maths.Vector2D<int> size)
    {
        if (size.X > 0 && size.Y > 0)
            Vulkan?.PrimaryTarget?.Resize((uint)size.X, (uint)size.Y);
    }

    public void RequestClose()
    {
        _isClosing = true;
    }

    private unsafe void Shutdown()
    {
        Vulkan.Vk.DeviceWaitIdle(Vulkan.Device);
        OnShutdown();

        // Dispose remaining IoC singletons (systems, compute pipelines, ...) while the device is still alive.
        // Everything below is disposed explicitly, in dependency order.
        IoCManager.DisposeAllExcept(
            this, Window, Core, Vulkan, BufferManager, PipelineManager, SceneRayTracingManager,
            MeshManager, MaterialManager, TextureManager, ShadowPass, GBufferPass, DeferredPass, SurfaceLighting,
            UiRenderer, FontManager);

        ShadowPass.Dispose();
        GBufferPass.Dispose();
        DeferredPass.Dispose();
        SurfaceLighting.Dispose();

        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, DeferredSet0Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, GBufferMaterialSet0Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, GBufferSkinningSet1Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, ShadowSet1Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, GBufferSurfaceMaterialSet2Layout, null);

        UiRenderer.Dispose();
        FontManager.Dispose();
        PipelineManager.Dispose();
        SceneRayTracingManager.Dispose();
        MeshManager.Dispose();
        MaterialManager.Dispose();
        TextureManager.Dispose();
        BufferManager.Dispose();
        Core.Dispose();
        Vulkan.Dispose();
        Window.FramebufferResized -= OnFramebufferResized;
        Window.Dispose();
        IoCManager.Clear();
    }

    protected virtual void OnStartup() { }
    protected virtual void OnUpdate(float deltaTime) { }
    protected virtual void OnShutdown() { }
    public void Dispose() => RequestClose();
}
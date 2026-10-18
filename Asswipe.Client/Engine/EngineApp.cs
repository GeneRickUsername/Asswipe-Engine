using System;
using System.Diagnostics;
using System.Threading;
using Asswipe.Client.Components.Context;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;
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
    public DeferredRenderPass DeferredPass { get; private set; } = null!;
    public ShadowRenderPass ShadowPass { get; private set; } = null!;
    public SplashRenderPass SplashPass { get; private set; } = null!;

    // Descriptor Layouts
    public DescriptorSetLayout DeferredSet0Layout { get; private set; }
    public DescriptorSetLayout GBufferMaterialSet0Layout { get; private set; }
    public DescriptorSetLayout GBufferSkinningSet1Layout { get; private set; }
    public DescriptorSetLayout ShadowSet1Layout { get; private set; }

    public Core Core { get; private set; } = null!;

    private bool _isClosing = false;
    private readonly nint _hwnd;
    private readonly int _width;
    private readonly int _height;
    private readonly string _title;

    // Accept the Avalonia host HWND and initial viewport dimensions directly
    public EngineApp(nint hwnd, int width, int height, string title = "Asswipe Engine")
    {
        _title = title;
        _hwnd = hwnd;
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

            // High-performance continuous engine loop
            while (!_isClosing)
            {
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
            LogError($"{ex.Message}");
        }
    }

    private unsafe void InternalLoad()
    {
        // Initialize Vulkan directly  using the Avalonia HWND instead of a Silk Window
        Vulkan = new VulkanContext(_title, _hwnd, (uint)_width, (uint)_height);

        BufferManager = new VulkanBufferManager();

        SplashPass = new SplashRenderPass();
        SplashPass.Initialize("Assets/Fonts/BlackOpsOne/BlackOpsOne-Regular.ttf", 28.0f);

        DrawSplashText("Initializing Vulkan Context & Ray Tracing...", 0.1f);

        DeferredSet0Layout = FoxPipelineFactory.CreateDeferredLightingDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        GBufferMaterialSet0Layout = FoxPipelineFactory.CreateGBufferMaterialDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        GBufferSkinningSet1Layout = FoxPipelineFactory.CreateSkinningDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        ShadowSet1Layout = FoxPipelineFactory.CreateShadowMapDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);

        DrawSplashText("Allocating Render Passes & Buffers...", 0.4f);

        SceneRayTracingManager = new SceneRayTracingManager();
        MeshManager = new VulkanMeshManager();
        SceneRayTracingManager.Initialize(MeshManager);
        TextureManager = new VulkanTextureManager();
        MaterialManager = new VulkanMaterialManager();
        MaterialManager.Initialize(GBufferMaterialSet0Layout, GBufferSkinningSet1Layout);

        DrawSplashText("Loading Engine Prototypes...", 0.7f);

        Core = new Core();
        PipelineManager = new VulkanPipelineManager();

        DeferredPass = new DeferredRenderPass();
        DeferredPass.Initialize(DeferredSet0Layout);
        ShadowPass = new ShadowRenderPass();
        ShadowPass.Initialize(ShadowSet1Layout, Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        GBufferPass = new GBufferRenderPass();
        GBufferPass.Initialize(GBufferSkinningSet1Layout);

        Core.Initialize("Assets/Prototypes");
        PipelineManager.CompileShaderPrototypes(PipelineManager);

        DrawSplashText("Compiling Shaders...", 0.7f);

        Vulkan.PrimaryTarget.Swapchain.OnSwapchainResized += OnSwapchainResized;
        OnSwapchainResized(Vulkan.PrimaryTarget.Swapchain.Extent);

        DrawSplashText("Starting Engine...", 1.0f);
        Core.RegisterSystems();
        OnStartup();
    }

    public void DrawSplashText(string message, float progressPercent = 0.0f)
    {
        SplashPass.Draw(Vulkan.PrimaryTarget, message, progressPercent);
    }

    private void InternalUpdate(float deltaTime)
    {
        if (_isClosing) return;

        Core.TickUpdate(deltaTime);
        OnUpdate(deltaTime);
        Input.Update();
    }

    private unsafe void InternalRender(float deltaTime)
    {
        var swapchain = Vulkan.PrimaryTarget.Swapchain;
        if (!swapchain.BeginFrame(out CommandBuffer cmd)) return;

        Viewport viewport = new() { Width = swapchain.Extent.Width, Height = swapchain.Extent.Height, MinDepth = 0.0f, MaxDepth = 1.0f };
        Vulkan.Vk.CmdSetViewport(cmd, 0, 1, &viewport);

        Rect2D scissor = new() { Extent = swapchain.Extent };
        Vulkan.Vk.CmdSetScissor(cmd, 0, 1, &scissor);

        SceneRayTracingManager.BuildAccelerationStructure(cmd, Core.World, BufferManager, Vulkan);
        ShadowPass.UpdateDescriptorSet(swapchain.CurrentFrame);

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

        Core.TickRender(deltaTime);

        swapchain.EndFrame(cmd);
        MeshManager.Tick();
        TextureManager.Tick();
    }

    private void OnSwapchainResized(Extent2D extent) => DeferredPass.ResizeTargets(extent, Vulkan.FindDepthFormat(), BufferManager.ProbeBuffer, BufferManager.LightBuffer, BufferManager.LightBufferSize, BufferManager.CountsBuffer, BufferManager.CountsBufferSize);

    public void ResizeViewport(int width, int height)
    {
        if (width > 0 && height > 0 && Vulkan?.PrimaryTarget?.Swapchain != null)
        {
            Vulkan.PrimaryTarget.Swapchain.IsSizeDirty = true;
        }
    }

    public void RequestClose()
    {
        _isClosing = true;
    }

    private unsafe void Shutdown()
    {
        Vulkan.Vk.DeviceWaitIdle(Vulkan.Device);
        OnShutdown();

        SplashPass.Dispose();
        ShadowPass.Dispose();
        GBufferPass.Dispose();
        DeferredPass.Dispose();

        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, DeferredSet0Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, GBufferMaterialSet0Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, GBufferSkinningSet1Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, ShadowSet1Layout, null);

        PipelineManager.Dispose();
        SceneRayTracingManager.Dispose();
        MeshManager.Dispose();
        MaterialManager.Dispose();
        TextureManager.Dispose();
        BufferManager.Dispose();
        Core.Dispose();
        Vulkan.Dispose();
        IoCManager.DisposeAll();
    }

    protected virtual void OnStartup() { }
    protected virtual void OnUpdate(float deltaTime) { }
    protected virtual void OnShutdown() { }
    public void Dispose() => RequestClose();
}
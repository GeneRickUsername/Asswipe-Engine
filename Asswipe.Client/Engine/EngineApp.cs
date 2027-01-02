using System.Diagnostics;
using Arch.Core.Extensions;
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
using Asswipe.Shared.Maps;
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
    public SpringRenderPass SpringPass { get; private set; } = null!;
    public ParticleRenderPass ParticlePass { get; private set; } = null!;
    public PuddleRenderPass PuddlePass { get; private set; } = null!;
    public FoliageRenderPass FoliagePass { get; private set; } = null!;
    public SurfaceInteractionPass SurfaceInteraction { get; private set; } = null!;
    public LocalFluidPass LocalFluid { get; private set; } = null!;
    public GrassPass GrassPass { get; private set; } = null!;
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
    private string? _screenshotMap;
    private string? _screenshotOutPath;
    private int _screenshotRemainingFrames;
    private bool _screenshotMapLoaded;
    private bool _screenshotWormholeExit;
    private bool _screenshotForest;
    private bool _screenshotCoast;
    private bool _screenshotOverlayColliders;
    private bool _screenshotProfilers;
    private bool _screenshotTeleported;
    private double _screenshotWaitSeconds;
    private double _screenshotElapsedSeconds;
    private uint _screenshotDebugGround;

    private string? _animCaptureDir;
    private string? _animCaptureSuiteId;
    private bool _animCaptureOpened;
    private int _animCaptureStep;
    private int _animCaptureWaitFrames;

    private string? _editorCaptureMap;
    private string? _editorCaptureDir;
    private int _editorCaptureStep;
    private int _editorCaptureWaitFrames;

    private string? _clothingCaptureDir;
    private int _clothingCaptureStep;
    private int _clothingCaptureWaitFrames;

    private string? _plantCaptureDir;
    private int _plantCaptureStep;
    private int _plantCaptureWaitFrames;

    private string? _furOverlayCaptureDir;
    private int _furOverlayCaptureStep;
    private int _furOverlayCaptureWaitFrames;

    private string? _dialogueCaptureDir;
    private int _dialogueCaptureStep;
    private int _dialogueCaptureWaitFrames;
    private Arch.Core.Entity _dialogueCaptureNpc = Arch.Core.Entity.Null;

    private string? _benchMap;
    private string _benchProto = "BlueHeavyTrooper";
    private string _benchMode = "normal";
    private float _benchDurationSec;
    private bool _benchMapLoaded;
    private bool _benchSpawned;
    private bool _benchProfilerReset;
    private float _benchWarmupSec;
    private float _benchElapsedSec;
    private int _benchFrames;
    private double _benchLogicSum, _benchRenderSum, _benchFrameSum, _benchFrameMax;
    private double _secFrameSum, _secLogicSum, _secRenderSum;
    private int _secFrames, _lastLogSec;
    private double _renderBeginMs, _renderTickMs, _renderEndMs;
    private float _pendingRenderDt, _pendingSimComputeDt;

    private string? _netTestAddress, _netTestUser, _netTestPass;
    private float _netTestDurationSec, _netTestMoveX, _netTestElapsedSec;
    private bool _netTestStarted;
    private Silk.NET.Maths.Vector3D<double> _netTestLocalStart;
    private bool _netTestLocalStartSet;
    private readonly Dictionary<uint, Silk.NET.Maths.Vector3D<double>> _netTestRemoteFirstPos = new();
    private readonly Dictionary<uint, Silk.NET.Maths.Vector3D<double>> _netTestRemoteLastPos = new();
    private readonly Dictionary<uint, HashSet<Asswipe.Shared.Components.Movement.MovementMode>> _netTestRemoteModes = new();
    private readonly Dictionary<uint, float> _netTestRemotePeakSpeed = new();
    private int _netTestJumpPulses;

    public void ConfigureNetTest(string address, string user, string pass, float durationSec = 8f, float moveX = 1f)
    {
        _netTestAddress = address;
        _netTestUser = user;
        _netTestPass = pass;
        _netTestDurationSec = Math.Clamp(durationSec, 3f, 30f);
        _netTestMoveX = moveX;
        _netTestElapsedSec = 0f;
        _netTestStarted = false;
        _netTestLocalStartSet = false;
        _netTestRemoteFirstPos.Clear();
        _netTestRemoteLastPos.Clear();
    }

    public void ConfigureBench300(string mapId, float durationSec = 15f, string proto = "BlueHeavyTrooper", string mode = "normal")
    {
        _benchMap = mapId;
        _benchProto = string.IsNullOrWhiteSpace(proto) ? "BlueHeavyTrooper" : proto;
        _benchMode = string.IsNullOrWhiteSpace(mode) ? "normal" : mode.ToLowerInvariant();
        _benchDurationSec = Math.Clamp(durationSec, 3f, 60f);
        _benchMapLoaded = false;
        _benchSpawned = false;
        _benchProfilerReset = false;
        _benchWarmupSec = 1.5f;
        _benchElapsedSec = 0f;
        _benchFrames = 0;
        _benchLogicSum = _benchRenderSum = _benchFrameSum = _benchFrameMax = 0;
        _secFrameSum = _secLogicSum = _secRenderSum = 0;
        _secFrames = 0;
        _lastLogSec = 0;
    }

    /// <summary>Configures CLI screenshot mode: loads <paramref name="mapId"/>, renders <paramref name="frames"/> frames, saves PNG to <paramref name="outPath"/>, and exits.</summary>
    public void ConfigureScreenshot(string mapId, string outPath, int frames = 45, bool wormholeExit = false, uint debugGroundMode = 0, bool forest = false, bool overlayColliders = false, bool coast = false, bool profilers = false)
    {
        Input.AllowCursorCapture = false;
        _screenshotMap = mapId;
        _screenshotOutPath = outPath;
        _screenshotRemainingFrames = Math.Max(2, frames);
        _screenshotMapLoaded = false;
        _screenshotWormholeExit = wormholeExit;
        _screenshotForest = forest;
        _screenshotCoast = coast;
        _screenshotOverlayColliders = overlayColliders;
        _screenshotProfilers = profilers;
        _screenshotTeleported = false;
        _screenshotDebugGround = debugGroundMode;
        _screenshotWaitSeconds = profilers ? frames / 60.0 : 0.0;
        _screenshotElapsedSeconds = 0.0;
    }

    public void ConfigureAnimCapture(string suiteId, string outDir)
    {
        Input.AllowCursorCapture = false;
        _animCaptureSuiteId = suiteId;
        _animCaptureDir = outDir;
        _animCaptureOpened = false;
        _animCaptureStep = 0;
        _animCaptureWaitFrames = 18;
    }

    public void ConfigureEditorCapture(string mapId, string outDir)
    {
        Input.AllowCursorCapture = false;
        _editorCaptureMap = mapId;
        _editorCaptureDir = outDir;
        _editorCaptureStep = 0;
        _editorCaptureWaitFrames = 12;
    }

    public void ConfigureClothingCapture(string outDir)
    {
        Input.AllowCursorCapture = false;
        _clothingCaptureDir = outDir;
        _clothingCaptureStep = 0;
        _clothingCaptureWaitFrames = 10;
    }

    public void ConfigurePlantCapture(string outDir)
    {
        Input.AllowCursorCapture = false;
        _plantCaptureDir = outDir;
        _plantCaptureStep = 0;
        _plantCaptureWaitFrames = 10;
    }

    public void ConfigureFurOverlayCapture(string outDir)
    {
        Input.AllowCursorCapture = false;
        _furOverlayCaptureDir = outDir;
        _furOverlayCaptureStep = 0;
        _furOverlayCaptureWaitFrames = 10;
    }

    public void ConfigureDialogueCapture(string outDir)
    {
        Input.AllowCursorCapture = false;
        _dialogueCaptureDir = outDir;
        _dialogueCaptureStep = 0;
        _dialogueCaptureWaitFrames = 24;
    }

    /// <summary>When false, skips the 60 FPS sleep cap (used by benchmarks and headless test scenarios).</summary>
    protected virtual bool CapFrameRate => _benchMap == null;

    /// <summary>When non-null, each main-loop iteration advances simulation by this fixed delta instead of wall-clock time.</summary>
    protected virtual float? FixedFrameDelta => null;

    /// <summary>When true, skips the Vulkan render/present pass for the current tick.</summary>
    protected virtual bool SkipRenderThisFrame => false;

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

                // Calculate delta time in seconds (or deterministic fixed step for scenarios)
                float dt;
                if (FixedFrameDelta is { } fixedDt)
                {
                    dt = fixedDt;
                }
                else
                {
                    dt = (float)(deltaTicks / frequency);
                    // Prevent huge delta time spikes if execution pauses/breakpoints hit
                    if (dt > 0.1f) dt = 0.016f;
                }

                // --- 1. MEASURE INDEPENDENT LOGIC LOOP TIME ---
                logicStopwatch.Restart();
                InternalUpdate(dt);
                logicStopwatch.Stop();
                TimeSpan logicElapsedTime = logicStopwatch.Elapsed;

                // --- 2. MEASURE INDEPENDENT RENDER LOOP TIME ---
                renderStopwatch.Restart();
                if (SkipRenderThisFrame)
                {
                    var ext = Vulkan.PrimaryTarget.Swapchain.Extent;
                    RenderFrameContext.ViewportWidth = (int)ext.Width;
                    RenderFrameContext.ViewportHeight = (int)ext.Height;
                }
                else
                {
                    InternalRender(dt);
                }
                renderStopwatch.Stop();
                TimeSpan renderElapsedTime = renderStopwatch.Elapsed;

                // Optional: Expose these via your metrics class if desired
                EngineMetrics.LogicTime = logicElapsedTime;
                EngineMetrics.RenderTime = renderElapsedTime;

                // Close the profiler frame (logic + render CPU time, excluding the frame-cap sleep)
                Core.SystemRegistry.Profiler.EndFrame(logicElapsedTime.TotalMilliseconds + renderElapsedTime.TotalMilliseconds);

                // Frame throttling / CPU yield (skip artificial 60 FPS sleep when uncapped)
                if (CapFrameRate)
                {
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
        SpringPass = new SpringRenderPass();
        SpringPass.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        PuddlePass = new PuddleRenderPass();
        PuddlePass.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        FoliagePass = new FoliageRenderPass();
        FoliagePass.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        uint simFramesInFlight = Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight + 1u;
        SurfaceInteraction = new SurfaceInteractionPass();
        SurfaceInteraction.Initialize(simFramesInFlight);
        LocalFluid = new LocalFluidPass();
        LocalFluid.Initialize(simFramesInFlight);
        GrassPass = new GrassPass();
        GrassPass.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
        Wormholes = new WormholePass();
        Wormholes.Initialize(Vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);

        PictureEffects = new PictureEffectsPass();
        PictureEffects.Initialize();

        Core.Initialize();
        PipelineManager.CompileShaderPrototypes(PipelineManager);
        Vulkan.SavePipelineCache();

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
        bool deterministicMode = FixedFrameDelta != null || (_screenshotOutPath != null && !_screenshotProfilers) || _animCaptureDir != null || _editorCaptureDir != null || _clothingCaptureDir != null || _benchMap != null;
        bool bypassEnabled = !deterministicMode && (IoCManager.TryResolve<Asswipe.Client.Systems.GraphicsSettingsSystem>()?.Current.RenderBypass ?? false);

        long tr0 = Stopwatch.GetTimestamp();
        if (!swapchain.BeginFrame(out CommandBuffer cmd, waitIfBusy: !bypassEnabled))
        {
            _renderBeginMs = Stopwatch.GetElapsedTime(tr0).TotalMilliseconds;
            _pendingRenderDt = MathF.Min(_pendingRenderDt + deltaTime, 0.25f);

            // Keep viewport dimensions fresh for UI layout/input even on bypassed render ticks
            RenderFrameContext.ViewportHeight = (int)swapchain.Extent.Height;
            RenderFrameContext.ViewportWidth = (int)swapchain.Extent.Width;

            // Never skip stateful simulation compute (local water waves, local wind PDE, footstep/surface interaction),
            // but rate-limit bypass submits to ~60 Hz (16 ms) so 140+ Hz CPU ticks don't spam the graphics queue and
            // cause WDDM preemption stalls on the in-flight graphics frame!
            bool ranCompute = false;
            float accumSimDt = _pendingSimComputeDt + deltaTime;
            if (!RenderFrameContext.MapEditorView && accumSimDt >= 0.016f && swapchain.TryBeginComputeBypass(out CommandBuffer computeCmd))
            {
                float simDt = MathF.Min(accumSimDt, 0.10f);
                _pendingSimComputeDt = 0f;
                RenderFrameContext.SimComputeDeltaTime = simDt;
                IoCManager.TryResolve<Asswipe.Client.Systems.Ground.SurfaceInteractionSystem>()?.Update(simDt);
                IoCManager.TryResolve<Asswipe.Client.Systems.Ground.LocalFluidSystem>()?.Update(simDt);
                RenderFrameContext.SimComputeDeltaTime = 0f;

                SurfaceInteraction.Record(computeCmd, swapchain.ComputeBypassSlot);
                LocalFluid.Record(computeCmd, swapchain.ComputeBypassSlot, allowTerrainUpload: false);
                swapchain.EndComputeBypass(computeCmd);
                ranCompute = true;
            }
            else
            {
                _pendingSimComputeDt = MathF.Min(accumSimDt, 0.25f);
            }

            GpuTimers.RecordRenderDecision(rendered: false, ranComputeBypass: ranCompute);
            return;
        }
        _renderBeginMs = Stopwatch.GetElapsedTime(tr0).TotalMilliseconds;

        float renderDt = MathF.Min(_pendingRenderDt + deltaTime, 0.25f);
        float fullSimDt = MathF.Min(_pendingSimComputeDt + deltaTime, 0.10f);
        _pendingRenderDt = 0f;
        _pendingSimComputeDt = 0f;
        GpuTimers.RecordRenderDecision(rendered: true);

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
        // Never zero HostCountsPtr here: Frame N-1 may still be reading CountsBuffer on the GPU!
        // LightGatherSystem writes the exact ActiveLightCount after gathering lights.

        long tr1 = Stopwatch.GetTimestamp();
        RenderFrameContext.SimComputeDeltaTime = fullSimDt;
        Core.TickRender(renderDt);
        RenderFrameContext.SimComputeDeltaTime = 0f;

        // Screen-space overlays (widgets) composite on top of the lit swapchain image
        Core.TickOverlay(renderDt);
        GpuTimers.Mark(cmd, "Menus and labels");
        _renderTickMs = Stopwatch.GetElapsedTime(tr1).TotalMilliseconds;

        long tr2 = Stopwatch.GetTimestamp();
        swapchain.EndFrame(cmd);
        _renderEndMs = Stopwatch.GetElapsedTime(tr2).TotalMilliseconds;
        MeshManager.Tick();
        TextureManager.Tick();

        if (_screenshotOutPath != null)
        {
            if (!_screenshotMapLoaded && !string.IsNullOrEmpty(_screenshotMap))
            {
                _screenshotMapLoaded = true;
                SurfaceInteraction.DebugVisualizeMode = _screenshotDebugGround;
                if (_screenshotOverlayColliders)
                    IoCManager.Resolve<Asswipe.Client.Systems.Diagnostics.DebugOverlaySystem>().Layers |= Asswipe.Client.Systems.Diagnostics.DebugOverlayLayers.Colliders;
                var sp = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.SinglePlayerSystem>();
                if (!sp.Play(_screenshotMap))
                    LogError($"[Screenshot] Failed to load map '{_screenshotMap}': {sp.LastError}");
                if (_screenshotProfilers)
                {
                    Asswipe.Client.Systems.UI.UiRequests.OpenVisualizer(Core.World, Asswipe.Client.Systems.UI.DevTools.SystemProfilerViewSystem.VisualizerId);
                    Asswipe.Client.Systems.UI.UiRequests.OpenVisualizer(Core.World, Asswipe.Client.Systems.UI.DevTools.GpuProfilerViewSystem.VisualizerId);
                }
            }
            else
            {
                if (_screenshotProfilers) _screenshotElapsedSeconds += renderDt;
                if ((_screenshotWormholeExit || _screenshotForest || _screenshotCoast) && !_screenshotTeleported && _screenshotRemainingFrames > 10)
                {
                    bool didTeleport = false;
                    Silk.NET.Maths.Vector3D<double> targetPos = default;
                    System.Numerics.Quaternion targetRot = System.Numerics.Quaternion.Identity;
                    string label = "";

                    if (_screenshotWormholeExit)
                    {
                        var wh = IoCManager.Resolve<Asswipe.Shared.Systems.Wormholes.WormholeSystem>();
                        if (wh.Open.Count > 0)
                        {
                            var end = wh.Open[0].Far;
                            var outFwd = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, end.Facing);
                            var outUp = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, end.Facing);
                            targetPos = end.Center + new Silk.NET.Maths.Vector3D<double>(outFwd.X * 6.0 + outUp.X * 1.2, outFwd.Y * 6.0 + outUp.Y * 1.2, outFwd.Z * 6.0 + outUp.Z * 1.2);
                            targetRot = end.Facing;
                            label = "wormhole exit";
                            didTeleport = true;
                        }
                    }
                    else if (_screenshotForest)
                    {
                        var gSys = IoCManager.Resolve<Asswipe.Shared.Systems.Ground.GroundSystem>();
                        var proto = IoCManager.Resolve<Asswipe.Shared.YAML.PrototypeManager>();
                        var eyeNow = Asswipe.Client.Context.RenderFrameContext.Eye;
                        var planet = gSys.Nearest(eyeNow, out var pFrame);
                        if (planet != Arch.Core.Entity.Null)
                        {
                            var pComp = Core.World.Get<Asswipe.Shared.Components.Planet.PlanetComponent>(planet);
                            var g = gSys.Soon(pComp);
                            if (g != null)
                            {
                                var biomes = pComp.BiomeList.Select(id => proto.TryIndex<Asswipe.Shared.Prototypes.BiomePrototype>(id.Id!)).Where(b => b != null).Cast<Asswipe.Shared.Prototypes.BiomePrototype>().ToArray();
                                double seaM = g.SeaLevelMeters;
                                var startDir = Silk.NET.Maths.Vector3D.Normalize(pFrame.In(eyeNow));
                                var refAx = Math.Abs(startDir.Y) < 0.92 ? new Silk.NET.Maths.Vector3D<double>(0, 1, 0) : new Silk.NET.Maths.Vector3D<double>(1, 0, 0);
                                var tU = Silk.NET.Maths.Vector3D.Normalize(Silk.NET.Maths.Vector3D.Cross(refAx, startDir));
                                var tV = Silk.NET.Maths.Vector3D.Cross(startDir, tU);

                                // Spiral-search planet surface for the closest dense forest biome (LeafLitter / Taiga / TemperateForest / Rainforest)
                                bool foundForest = false;
                                Silk.NET.Maths.Vector3D<double> bestDir = startDir;
                                double bestH = 0;
                                string bestBiomeId = "";
                                for (int ring = 1; ring <= 48 && !foundForest; ring++)
                                {
                                    double angDist = (ring * 120.0) / g.Radius;
                                    int steps = Math.Max(16, ring * 6);
                                    for (int s = 0; s < steps; s++)
                                    {
                                        double a = s * (Math.PI * 2.0) / steps;
                                        var candDir = Silk.NET.Maths.Vector3D.Normalize(startDir + (tU * Math.Cos(a) + tV * Math.Sin(a)) * angDist);
                                        var gp = g.At(candDir);
                                        if (gp.Height < seaM + 5.0) continue;
                                        // Find nearest biome
                                        Asswipe.Shared.Prototypes.BiomePrototype? nearest = null;
                                        float bestD2 = float.MaxValue;
                                        foreach (var b in biomes)
                                        {
                                            float tn = Math.Clamp((b.Temperature + 150f) / 300f, 0f, 1f);
                                            float dr = gp.Rain - b.Precipitation, dt = gp.Warmth - tn;
                                            float d2 = dr * dr + dt * dt;
                                            if (d2 < bestD2) { bestD2 = d2; nearest = b; }
                                        }
                                        if (nearest != null && (nearest.Ground == Asswipe.Shared.Prototypes.GroundLayer.LeafLitter || nearest.ID.Contains("forest", StringComparison.OrdinalIgnoreCase) || nearest.ID.Contains("taiga", StringComparison.OrdinalIgnoreCase)))
                                        {
                                            // Verify we're deep inside the forest (not just a 1-cell border sliver): step 250 m further along radial direction!
                                            var deeper = Silk.NET.Maths.Vector3D.Normalize(startDir + (tU * Math.Cos(a) + tV * Math.Sin(a)) * ((ring * 120.0 + 280.0) / g.Radius));
                                            var gpDeep = g.At(deeper);
                                            if (gpDeep.Height >= seaM + 5.0)
                                            {
                                                bestDir = deeper;
                                                bestH = gpDeep.Height;
                                            }
                                            else
                                            {
                                                bestDir = candDir;
                                                bestH = gp.Height;
                                            }
                                            bestBiomeId = nearest.ID;
                                            foundForest = true;
                                            break;
                                        }
                                    }
                                }

                                if (foundForest)
                                {
                                    var surfLocal = bestDir * (g.Radius + bestH + 2.0);
                                    targetPos = pFrame.Out(surfLocal);
                                    var upD = pFrame.OutWay(bestDir);
                                    var upW = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3((float)upD.X, (float)upD.Y, (float)upD.Z));
                                    var fwdW = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(MathF.Abs(upW.Y) < 0.9f ? System.Numerics.Vector3.UnitY : System.Numerics.Vector3.UnitX, upW));
                                    var rightW = System.Numerics.Vector3.Cross(upW, fwdW);
                                    targetRot = System.Numerics.Quaternion.CreateFromRotationMatrix(new System.Numerics.Matrix4x4(
                                        rightW.X, rightW.Y, rightW.Z, 0, upW.X, upW.Y, upW.Z, 0, fwdW.X, fwdW.Y, fwdW.Z, 0, 0, 0, 0, 1));
                                    label = $"closest forest '{bestBiomeId}'";
                                    didTeleport = true;
                                }
                            }
                        }
                    }
                    else if (_screenshotCoast)
                    {
                        var gSys = IoCManager.Resolve<Asswipe.Shared.Systems.Ground.GroundSystem>();
                        var eyeNow = Asswipe.Client.Context.RenderFrameContext.Eye;
                        var planet = gSys.Nearest(eyeNow, out var pFrame);
                        if (planet != Arch.Core.Entity.Null)
                        {
                            var pComp = Core.World.Get<Asswipe.Shared.Components.Planet.PlanetComponent>(planet);
                            var g = gSys.Soon(pComp);
                            if (g != null)
                            {
                                double seaM = g.SeaLevelMeters;
                                var startDir = Silk.NET.Maths.Vector3D.Normalize(pFrame.In(eyeNow));
                                var refAx = Math.Abs(startDir.Y) < 0.92 ? new Silk.NET.Maths.Vector3D<double>(0, 1, 0) : new Silk.NET.Maths.Vector3D<double>(1, 0, 0);
                                var tU = Silk.NET.Maths.Vector3D.Normalize(Silk.NET.Maths.Vector3D.Cross(refAx, startDir));
                                var tV = Silk.NET.Maths.Vector3D.Cross(startDir, tU);

                                // Find a scenic shoreline spot (+1.8..+4.5 m above sea) facing directly out over open sea + adjacent coastline!
                                bool foundCoast = false;
                                Silk.NET.Maths.Vector3D<double> bestDir = startDir, bestLookDir = tU;
                                double bestH = seaM + 2.0;
                                for (int ring = 1; ring <= 40 && !foundCoast; ring++)
                                {
                                    double angDist = (ring * 18.0) / g.Radius;
                                    int steps = Math.Max(24, ring * 8);
                                    for (int s = 0; s < steps; s++)
                                    {
                                        double a = s * (Math.PI * 2.0) / steps;
                                        var candDir = Silk.NET.Maths.Vector3D.Normalize(startDir + (tU * Math.Cos(a) + tV * Math.Sin(a)) * angDist);
                                        double h = g.HeightOf(candDir);
                                        if (h < seaM + 1.4 || h > seaM + 4.5) continue;
                                        // Check 8 compass directions at 35 m & 90 m to find open sea + adjacent shore
                                        var cRef = Math.Abs(candDir.Y) < 0.92 ? new Silk.NET.Maths.Vector3D<double>(0, 1, 0) : new Silk.NET.Maths.Vector3D<double>(1, 0, 0);
                                        var cU = Silk.NET.Maths.Vector3D.Normalize(Silk.NET.Maths.Vector3D.Cross(cRef, candDir));
                                        var cV = Silk.NET.Maths.Vector3D.Cross(candDir, cU);
                                        for (int d = 0; d < 8; d++)
                                        {
                                            double da = d * (Math.PI * 0.25);
                                            var dirOut = cU * Math.Cos(da) + cV * Math.Sin(da);
                                            var dirRight = cU * Math.Cos(da + 0.55) + cV * Math.Sin(da + 0.55);
                                            double h35 = g.HeightOf(Silk.NET.Maths.Vector3D.Normalize(candDir + dirOut * (35.0 / g.Radius)));
                                            double h90 = g.HeightOf(Silk.NET.Maths.Vector3D.Normalize(candDir + dirOut * (90.0 / g.Radius)));
                                            double hSide = g.HeightOf(Silk.NET.Maths.Vector3D.Normalize(candDir + dirRight * (45.0 / g.Radius)));
                                            if (h35 < seaM - 1.5 && h90 < seaM - 4.0 && hSide > seaM + 2.5)
                                            {
                                                bestDir = candDir;
                                                bestH = h;
                                                // Look diagonally along the beach & out toward open ocean + adjacent headland!
                                                bestLookDir = Silk.NET.Maths.Vector3D.Normalize(dirOut * 0.72 + dirRight * 0.69);
                                                foundCoast = true;
                                                break;
                                            }
                                        }
                                        if (foundCoast) break;
                                    }
                                }
                                if (foundCoast)
                                {
                                    var surfLocal = bestDir * (g.Radius + bestH + 1.2);
                                    targetPos = pFrame.Out(surfLocal);
                                    var upD = pFrame.OutWay(bestDir);
                                    var lookD = pFrame.OutWay(bestLookDir);
                                    var upW = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3((float)upD.X, (float)upD.Y, (float)upD.Z));
                                    var fwdW = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3((float)lookD.X, (float)lookD.Y, (float)lookD.Z));
                                    fwdW = System.Numerics.Vector3.Normalize(fwdW - upW * System.Numerics.Vector3.Dot(fwdW, upW));
                                    var rightW = System.Numerics.Vector3.Cross(upW, fwdW);
                                    targetRot = System.Numerics.Quaternion.CreateFromRotationMatrix(new System.Numerics.Matrix4x4(
                                        rightW.X, rightW.Y, rightW.Z, 0, upW.X, upW.Y, upW.Z, 0, fwdW.X, fwdW.Y, fwdW.Z, 0, 0, 0, 0, 1));
                                    label = $"scenic coast (+{bestH - seaM:F1}m)";
                                    didTeleport = true;
                                }
                            }
                        }
                    }

                    if (didTeleport)
                    {
                        _screenshotTeleported = true;
                        var plyQ = new Arch.Core.QueryDescription().WithAll<Asswipe.Shared.Components.Movement.CombatMovementComponent, Asswipe.Shared.Components.TransformComponent>();
                        var phys = IoCManager.Resolve<Asswipe.Shared.Physics.PhysicsContext>();
                        Core.World.Query(in plyQ, (Arch.Core.Entity pe, ref Asswipe.Shared.Components.Movement.CombatMovementComponent pm, ref Asswipe.Shared.Components.TransformComponent pt) =>
                        {
                            if (!pm.PlayerControlled) return;
                            pt.Position = targetPos;
                            pt.Rotation = targetRot;
                            if (Core.World.Has<Asswipe.Shared.Components.RigidBodyComponent>(pe))
                            {
                                var body = Core.World.Get<Asswipe.Shared.Components.RigidBodyComponent>(pe);
                                if (phys.Simulation.Bodies.BodyExists(body.Handle))
                                {
                                    var bRef = phys.Simulation.Bodies.GetBodyReference(body.Handle);
                                    bRef.Pose.Position = phys.Places.In(targetPos);
                                    bRef.Pose.Orientation = targetRot;
                                    bRef.Velocity.Linear = System.Numerics.Vector3.Zero;
                                    bRef.Velocity.Angular = System.Numerics.Vector3.Zero;
                                    bRef.Awake = true;
                                }
                            }
                        });
                        Core.SystemRegistry.Profiler.Reset();
                        Console.WriteLine($"[Screenshot] Teleported player to {label} ({targetPos.X:F1}, {targetPos.Y:F1}, {targetPos.Z:F1})");
                    }
                }

                bool screenshotReady = _screenshotProfilers
                    ? _screenshotElapsedSeconds >= _screenshotWaitSeconds
                    : --_screenshotRemainingFrames <= 0;
                if (screenshotReady)
                {
                    try
                    {
                        var img = swapchain.SwapchainImages[swapchain.ImageIndex];
                        TextureManager.SaveSwapchainImageToPng(img, swapchain.Extent.Width, swapchain.Extent.Height, swapchain.ImageFormat, _screenshotOutPath);
                        Console.WriteLine($"Saved screenshot to {Path.GetFullPath(_screenshotOutPath)}");
                        var (bypassPct, simPct) = GpuTimers.GetBypassStats();
                        Console.WriteLine($"[Screenshot Bypass] Bypass={bypassPct:F1}% SimComputeKept={simPct:F1}% Elapsed={_screenshotElapsedSeconds:F2}s");
                        double gpuSum = 0;
                        Console.WriteLine($"[Screenshot GPU] Foliage: LOD0={FoliagePass.Lod0Drawn}, Impostors={FoliagePass.ImpostorsDrawn}, TLAS_Foliage={SceneRayTracingManager.Foliage.Count} | GrassBlades: Near={GrassPass.LastNearBladeCount}, Mid={GrassPass.LastMidBladeCount}, Far={GrassPass.LastFarBladeCount} | InteractTiles={SurfaceInteraction.ActiveTileCount}");
                        foreach (var (name, ms) in GpuTimers.Milliseconds.OrderByDescending(kv => kv.Value))
                        {
                            gpuSum += ms;
                            Console.WriteLine($"  GPU {name,-24} {ms,7:F3} ms");
                        }
                        Console.WriteLine($"  GPU TOTAL                   {gpuSum,7:F3} ms ({(gpuSum > 0.001 ? 1000.0 / gpuSum : 0):F0} GPU FPS equiv)");
                        var profiler = Core.SystemRegistry.Profiler;
                        profiler.ComputeAggregates();
                        Console.WriteLine("[Screenshot CPU] Top 10 Systems (Avg / Max ms):");
                        foreach (var st in profiler.Systems.OrderByDescending(s => s.AverageMs).Take(10))
                            Console.WriteLine($"  CPU {st.Name,-30} avg={st.AverageMs,6:F3} ms  max={st.MaxMs,6:F3} ms");
                    }
                    catch (Exception ex)
                    {
                        LogError($"[Screenshot] Failed to save '{_screenshotOutPath}': {ex.Message}");
                    }
                    _screenshotOutPath = null;
                    RequestClose();
                }
            }
        }

        if (_animCaptureDir != null)
        {
            StepAnimRefCapture(swapchain);
        }

        if (_editorCaptureDir != null)
        {
            StepEditorCapture(swapchain);
        }
        if (_clothingCaptureDir != null)
        {
            StepClothingCapture(swapchain);
        }
        if (_plantCaptureDir != null)
        {
            StepPlantCapture(swapchain);
        }
        if (_furOverlayCaptureDir != null)
        {
            StepFurOverlayCapture(swapchain);
        }
        if (_dialogueCaptureDir != null)
        {
            StepDialogueCapture(swapchain);
        }

        if (_benchMap != null)
        {
            if (!_benchMapLoaded)
            {
                _benchMapLoaded = true;
                var sp = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.SinglePlayerSystem>();
                if (!sp.Play(_benchMap))
                {
                    Console.WriteLine($"[Bench300] Failed to load map '{_benchMap}': {sp.LastError}");
                    _benchMap = null;
                    RequestClose();
                }
                else
                {
                    Console.WriteLine($"[Bench300] Loaded map '{_benchMap}'. Waiting {_benchWarmupSec:0.0}s before running spawn300...");
                }
            }
            else if (!_benchSpawned)
            {
                _benchWarmupSec -= deltaTime;
                if (_benchWarmupSec <= 0f)
                {
                    _benchSpawned = true;
                    var console = IoCManager.Resolve<Asswipe.Client.Systems.UI.DevTools.DevConsoleSystem>();
                    if (_benchMode == "war")
                    {
                        console.Execute("spawnwar 300");
                    }
                    else if (_benchMode == "m16")
                    {
                        var grips = IoCManager.Resolve<Asswipe.Client.Systems.Combat.WeaponGripSystem>();
                        var plyQ = new Arch.Core.QueryDescription().WithAll<Asswipe.Shared.Components.Movement.CombatMovementComponent, Asswipe.Shared.Components.TransformComponent>();
                        Arch.Core.Entity player = Arch.Core.Entity.Null;
                        Silk.NET.Maths.Vector3D<double> playerPos = default;
                        Core.World.Query(in plyQ, (Arch.Core.Entity pe, ref Asswipe.Shared.Components.Movement.CombatMovementComponent pm, ref Asswipe.Shared.Components.TransformComponent pt) =>
                        {
                            if (pm.PlayerControlled) { player = pe; playerPos = pt.Position; }
                        });
                        if (player.IsAlive())
                        {
                            grips.Give(player, "M16");
                            console.Execute($"spawn M16Scope4x {playerPos.X:F2} {playerPos.Y + 1.2:F2} {playerPos.Z + 0.8:F2}");
                            Console.WriteLine($"[Bench300] Gave live M16 (m16.glb) to player #{player.Id} and spawned M16Scope4x at {playerPos}");
                        }
                    }
                    else if (_benchMode == "throat")
                    {
                        var wh = IoCManager.Resolve<Asswipe.Shared.Systems.Wormholes.WormholeSystem>();
                        foreach (var hole in wh.Open)
                        {
                            if (!hole.HasThroat) continue;
                            var target = hole.Throat;
                            var camQ = new Arch.Core.QueryDescription().WithAll<Asswipe.Shared.Components.Graphics.CameraComponent, Asswipe.Shared.Components.TransformComponent>();
                            Core.World.Query(in camQ, (Arch.Core.Entity ce, ref Asswipe.Shared.Components.Graphics.CameraComponent cc, ref Asswipe.Shared.Components.TransformComponent ct) =>
                            {
                                if (cc.IsActive) ct.Position = target;
                            });
                            var plyQ = new Arch.Core.QueryDescription().WithAll<Asswipe.Shared.Components.Movement.CombatMovementComponent, Asswipe.Shared.Components.TransformComponent>();
                            Core.World.Query(in plyQ, (Arch.Core.Entity pe, ref Asswipe.Shared.Components.Movement.CombatMovementComponent pm, ref Asswipe.Shared.Components.TransformComponent pt) =>
                            {
                                if (pm.PlayerControlled) pt.Position = target;
                            });
                            Console.WriteLine($"[Bench300] Teleported camera/player inside wormhole throat at ({target.X:F2}, {target.Y:F2}, {target.Z:F2}) R={hole.Radius:F2} L={hole.Length:F2}");
                            break;
                        }
                    }
                    else
                    {
                        string teamsFlag = _benchMode is "fight" or "normal" or "pain" ? "versus" : "same";
                        console.Execute($"spawn300 30 10 {_benchProto} {teamsFlag}");
                        if (_benchMode is "ragdoll" or "limp" or "active")
                            console.Execute($"ragdollall {_benchMode}");
                        else if (_benchMode is "pain" or "wounded")
                            console.Execute("woundall 45");
                    }
                    Core.SystemRegistry.Profiler.Reset();
                    Console.WriteLine($"[Bench300] Spawned 300 '{_benchProto}' (mode={_benchMode}). Sampling for {_benchDurationSec:0.0}s...");
                }
            }
            else
            {
                _benchElapsedSec += deltaTime;
                double frameMs = deltaTime * 1000.0;
                double logicMs = EngineMetrics.LogicTime.TotalMilliseconds;
                double renderMs = EngineMetrics.RenderTime.TotalMilliseconds;
                _secFrames++;
                _secFrameSum += frameMs;
                _secLogicSum += logicMs;
                _secRenderSum += renderMs;
                int curSec = (int)_benchElapsedSec;
                if (curSec > _lastLogSec && _secFrames > 0)
                {
                    _lastLogSec = curSec;
                    double sf = _secFrameSum / _secFrames;
                    var bp = IoCManager.TryResolve<Asswipe.Systems.Physics.BepuPhysicsSystem>();
                    var rs = IoCManager.TryResolve<Asswipe.Systems.Physics.RagdollSystem>();
                    int asleep = 0;
                    if (rs != null)
                        foreach (var (rg, _) in rs.Instances)
                            if (rg.IsAlive() && rg.Has<Asswipe.Shared.Components.Physics.RagdollComponent>() && rg.Get<Asswipe.Shared.Components.Physics.RagdollComponent>().Asleep) asleep++;
                    Console.WriteLine($"[Bench300 t={curSec,2}s] FPS={1000.0 / Math.Max(0.01, sf),5:F1} Frame={sf,5:F2}ms Logic={_secLogicSum / _secFrames,5:F2}ms Render={_secRenderSum / _secFrames,5:F2}ms | PhysBodies={bp?.ActiveBodies ?? 0} RagInst={rs?.Instances.Count ?? 0} Asleep={asleep}");
                    _secFrames = 0;
                    _secFrameSum = _secLogicSum = _secRenderSum = 0;
                }
                // Skip the first 1.0s of mesh-upload settling after spawning 300 soldiers
                if (_benchElapsedSec > 1.0f)
                {
                    if (!_benchProfilerReset)
                    {
                        _benchProfilerReset = true;
                        Core.SystemRegistry.Profiler.Reset();
                    }
                    _benchFrames++;
                    _benchFrameSum += frameMs;
                    if (frameMs > _benchFrameMax) _benchFrameMax = frameMs;
                    _benchLogicSum += logicMs;
                    _benchRenderSum += renderMs;
                }
                if (_benchElapsedSec >= _benchDurationSec)
                {
                    int n = Math.Max(1, _benchFrames);
                    double avgFrame = _benchFrameSum / n;
                    double avgFps = avgFrame > 0.001 ? 1000.0 / avgFrame : 0.0;
                    var anim = IoCManager.TryResolve<Asswipe.Client.Systems.Animation.AnimationEvaluationSystem>();
                    var bepu = IoCManager.TryResolve<Asswipe.Systems.Physics.BepuPhysicsSystem>();
                    var geom = IoCManager.TryResolve<Asswipe.Client.Systems.Vulkan.SceneGeometrySystem>();
                    var moveSys = IoCManager.TryResolve<Asswipe.Shared.Systems.Movement.CombatMovementSystem>();

                    Console.WriteLine("=== [Bench300] LIVE 300-PLAYER BENCHMARK REPORT ===");
                    Console.WriteLine($"Map: {_benchMap} | Proto: {_benchProto} | Mode: {_benchMode} | Duration: {_benchElapsedSec:F1}s | Sampled Frames: {_benchFrames}");
                    Console.WriteLine($"FPS: {avgFps:F1} | AvgFrame: {avgFrame:F2} ms | MaxFrame: {_benchFrameMax:F2} ms | Logic: {_benchLogicSum / n:F2} ms | RenderCPU: {_benchRenderSum / n:F2} ms");
                    Console.WriteLine($"RenderSplit: Begin={_renderBeginMs:F2}ms TLAS={SceneRayTracingManager.LastBuildMs:F2}ms Tick={_renderTickMs:F2}ms End={_renderEndMs:F2}ms");
                    if (anim != null)
                        Console.WriteLine($"Anim: Eval={anim.EvaluatedRigs} Defer={anim.DeferredRigs} Phys={anim.PhysicsPoses} | Layers={anim.LayersMs:F2}ms Commit={anim.CommitMs:F2}ms Targets={anim.TargetsMs:F2}ms");
                    if (moveSys != null)
                        Console.WriteLine($"Move: Stand={moveSys.ProfStandMs:F2}ms Swim={moveSys.ProfSwimMs:F2}ms Walls={moveSys.ProfWallsMs:F2}ms Depen={moveSys.ProfDepenMs:F2}ms Ground={moveSys.ProfGroundMs:F2}ms Head={moveSys.ProfHeadMs:F2}ms Bump={moveSys.ProfBumpMs:F2}ms");
                    if (bepu != null)
                        Console.WriteLine($"Physics: ActiveBodies={bepu.ActiveBodies} Steps={bepu.StepsLastFrame} Dropped={bepu.DroppedSteps} | Solver={bepu.SolverMs:F2}ms Callbacks={bepu.CallbackMs:F2}ms Proxy={bepu.ProxyMs:F2}ms");
                    var ragSys = IoCManager.TryResolve<Asswipe.Systems.Physics.RagdollSystem>();
                    if (ragSys != null)
                    {
                        int instCount = ragSys.Instances.Count, verletCount = 0, asleepCount = 0, bepuRags = 0;
                        foreach (var (rig, inst) in ragSys.Instances)
                        {
                            if (inst.Verlet != null) verletCount++;
                            else if (inst.DynamicBodyCount > 0) bepuRags++;
                            if (rig.IsAlive() && rig.Has<Asswipe.Shared.Components.Physics.RagdollComponent>() && rig.Get<Asswipe.Shared.Components.Physics.RagdollComponent>().Asleep) asleepCount++;
                        }
                        Console.WriteLine($"Ragdolls: Instances={instCount} HeroBepu={bepuRags} Verlet={verletCount} Asleep={asleepCount} DynamicBodies={ragSys.TotalDynamicBodies}");
                    }
                    var fxSys = IoCManager.TryResolve<Asswipe.Client.Systems.Combat.FirearmEffectsSystem>();
                    var wieldSys = IoCManager.TryResolve<Asswipe.Client.Systems.Combat.WieldSystem>();
                    if (fxSys != null)
                    {
                        int armed = 0, dead = 0, wounded = 0, aiming = 0;
                        var aiQ = new Arch.Core.QueryDescription().WithAll<Asswipe.Shared.Components.AI.AiComponent>();
                        Core.World.Query(in aiQ, (Arch.Core.Entity ent) =>
                        {
                            if (wieldSys != null && wieldSys.IsArmed(ent)) armed++;
                            if (ent.Has<Asswipe.Shared.Components.Body.DeadComponent>()) dead++;
                            if (ent.Has<Asswipe.Shared.Components.Body.NerveComponent>() && ent.Get<Asswipe.Shared.Components.Body.NerveComponent>().InPain) wounded++;
                            if (ent.Has<Asswipe.Shared.Components.Player.AimComponent>() && ent.Get<Asswipe.Shared.Components.Player.AimComponent>().Aiming) aiming++;
                        });
                        Console.WriteLine($"Firearms: Shots={fxSys.LocalShotsResolved} Hits={fxSys.LocalHits} Armed={armed} Aiming={aiming} InPain={wounded} Dead={dead}");
                    }
                    if (geom != null)
                        Console.WriteLine($"Culling: Frustum={geom.FrustumCullingEnabled} CulledMeshes={geom.CulledMeshesLastFrame}");

                    Console.WriteLine("--- GPU Timers (ms) ---");
                    double gpuSum = 0;
                    foreach (var (name, ms) in GpuTimers.Milliseconds.OrderByDescending(kv => kv.Value))
                    {
                        gpuSum += ms;
                        Console.WriteLine($"  {name,-24} {ms,7:F3} ms");
                    }
                    Console.WriteLine($"  {"TOTAL GPU",-24} {gpuSum,7:F3} ms");

                    Console.WriteLine("--- Top 25 Systems (Avg ms, last 240 frames) ---");
                    var profiler = Core.SystemRegistry.Profiler;
                    profiler.ComputeAggregates();
                    double allSysSum = 0, logicSysSum = 0, renderSysSum = 0;
                    foreach (var st in profiler.Systems)
                    {
                        allSysSum += st.AverageMs;
                        if (st.Phase is ExecutionPhase.Render or ExecutionPhase.Overlay or ExecutionPhase.Shadow) renderSysSum += st.AverageMs;
                        else logicSysSum += st.AverageMs;
                    }
                    Console.WriteLine($"  ALL SYSTEMS ({profiler.Systems.Count}): Total={allSysSum:F2}ms (LogicPhases={logicSysSum:F2}ms, RenderPhases={renderSysSum:F2}ms)");
                    foreach (var st in profiler.Systems.OrderByDescending(s => s.AverageMs).Take(45))
                        Console.WriteLine($"  {st.Name,-36} {st.Phase,-12} Avg={st.AverageMs,7:F3}ms Max={st.MaxMs,7:F3}ms ({st.PercentOfFrame,4:F1}%)");

                    _benchMap = null;
                    RequestClose();
                }
            }
        }

        if (_netTestAddress != null)
        {
            var accounts = IoCManager.Resolve<Asswipe.Client.Systems.Networking.AccountSystem>();
            var netPlayer = IoCManager.Resolve<Asswipe.Client.Systems.Networking.NetworkPlayerSystem>();
            if (!_netTestStarted)
            {
                _netTestStarted = true;
                Console.WriteLine($"[NetTest:{_netTestUser}] Connecting to {_netTestAddress}...");
                netPlayer.TestInputHook = local =>
                {
                    if (!local.IsAlive() || !local.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>()) return;
                    ref var cm = ref local.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>();
                    cm.Intent.Move = new System.Numerics.Vector2(_netTestMoveX, 0.75f);
                    cm.Intent.Run = true;
                    // Alternate crouch & periodic jump so gameplay logic state transitions replicate across clients too!
                    int phase = (int)(_netTestElapsedSec / 1.5);
                    cm.Intent.Duck = (phase % 3) == 1;
                    if (phase > _netTestJumpPulses && (phase % 3) == 2)
                    {
                        _netTestJumpPulses = phase;
                        cm.Intent.Jump = true;
                    }
                };
                accounts.Join(_netTestAddress, _netTestUser!, _netTestPass!);
            }
            _netTestElapsedSec += deltaTime;

            if (netPlayer.LocalPlayer.IsAlive() && netPlayer.LocalPlayer.Has<Asswipe.Shared.Components.TransformComponent>())
            {
                var pos = netPlayer.LocalPlayer.Get<Asswipe.Shared.Components.TransformComponent>().Position;
                if (!_netTestLocalStartSet)
                {
                    _netTestLocalStart = pos;
                    _netTestLocalStartSet = true;
                    Console.WriteLine($"[NetTest:{_netTestUser}] Local player spawned: NetId={netPlayer.AssignedNetId} Pos=({pos.X:F2}, {pos.Y:F2}, {pos.Z:F2})");
                }
            }

            // Track every replicated remote character entity (position + server-simulated logic modes/velocity) received from the server!
            var repQ = new Arch.Core.QueryDescription().WithAll<Asswipe.Shared.Components.Networking.NetworkIdComponent, Asswipe.Shared.Components.Movement.CombatMovementComponent, Asswipe.Shared.Components.TransformComponent>();
            Core.World.Query(in repQ, (Arch.Core.Entity e, ref Asswipe.Shared.Components.Networking.NetworkIdComponent nid, ref Asswipe.Shared.Components.Movement.CombatMovementComponent cm, ref Asswipe.Shared.Components.TransformComponent t) =>
            {
                uint rid = nid.NetId.Id;
                if (rid == netPlayer.AssignedNetId) return;
                if (!_netTestRemoteFirstPos.ContainsKey(rid))
                {
                    _netTestRemoteFirstPos[rid] = t.Position;
                    _netTestRemoteModes[rid] = new HashSet<Asswipe.Shared.Components.Movement.MovementMode>();
                    _netTestRemotePeakSpeed[rid] = 0f;
                    Console.WriteLine($"[NetTest:{_netTestUser}] Replicated REMOTE player NetId={rid} at ({t.Position.X:F2}, {t.Position.Y:F2}, {t.Position.Z:F2}) Mode={cm.Mode}");
                }
                _netTestRemoteLastPos[rid] = t.Position;
                _netTestRemoteModes[rid].Add(cm.Mode);
                float spd = cm.Velocity.Length();
                if (spd > _netTestRemotePeakSpeed[rid]) _netTestRemotePeakSpeed[rid] = spd;
            });

            if (_netTestElapsedSec >= _netTestDurationSec)
            {
                netPlayer.TestInputHook = null;
                var localEnd = netPlayer.LocalPlayer.IsAlive() ? netPlayer.LocalPlayer.Get<Asswipe.Shared.Components.TransformComponent>().Position : default;
                double localMoved = _netTestLocalStartSet ? (localEnd - _netTestLocalStart).Length : 0.0;
                Console.WriteLine($"=== [NetTest:{_netTestUser}] SUMMARY ===");
                Console.WriteLine($"Connected={Network.IsConnected} AssignedNetId={netPlayer.AssignedNetId} InputSeq={netPlayer.InputSequence} LocalMoved={localMoved:F2}m Error='{accounts.Error}'");
                Console.WriteLine($"RemotePlayersSeen={_netTestRemoteFirstPos.Count}");
                foreach (var (rid, first) in _netTestRemoteFirstPos)
                {
                    var last = _netTestRemoteLastPos[rid];
                    double rMoved = (last - first).Length;
                    string modes = string.Join(",", _netTestRemoteModes[rid]);
                    Console.WriteLine($"  Remote NetId={rid}: Start=({first.X:F2},{first.Y:F2},{first.Z:F2}) End=({last.X:F2},{last.Y:F2},{last.Z:F2}) ReplicatedDelta={rMoved:F2}m PeakSpeed={_netTestRemotePeakSpeed[rid]:F2}m/s Modes=[{modes}]");
                }
                _netTestAddress = null;
                RequestClose();
            }
        }
    }

    private void OnSwapchainResized(Extent2D extent)
    {
        DeferredPass.ResizeTargets(extent, Vulkan.FindDepthFormat(), BufferManager.LightBuffer, BufferManager.LightBufferSize, BufferManager.CountsBuffer, BufferManager.CountsBufferSize);
        Reflections.Resize(DeferredPass);
        Glass.Resize();
        SeaThrough.Resize();
        Wormholes.Resize();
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

    private void StepEditorCapture(VulkanSwapchain swapchain)
    {
        var screens = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.UiScreenSystem>();
        var editor = IoCManager.Resolve<Asswipe.Client.Systems.Editor.MapEditorSystem>();
        var spawn = IoCManager.Resolve<Asswipe.Client.Systems.UI.SpawnMenuSystem>();
        var proto = IoCManager.Resolve<Asswipe.Shared.YAML.PrototypeManager>();

        void Save(string name)
        {
            Directory.CreateDirectory(_editorCaptureDir!);
            string path = Path.Combine(_editorCaptureDir!, name);
            var img = swapchain.SwapchainImages[swapchain.ImageIndex];
            TextureManager.SaveSwapchainImageToPng(img, swapchain.Extent.Width, swapchain.Extent.Height, swapchain.ImageFormat, path);
            Console.WriteLine($"[EditorCapture] Saved {Path.GetFullPath(path)}");
        }

        int FindStampUid(string level)
        {
            var e = editor.Document.Entities.FirstOrDefault(x =>
                proto.Has<Asswipe.Shared.Components.Space.LevelStampComponent>(x) &&
                string.Equals(proto.Get<Asswipe.Shared.Components.Space.LevelStampComponent>(x).Level, level, StringComparison.OrdinalIgnoreCase));
            return e?.Uid ?? 0;
        }

        if (_editorCaptureStep == 0)
        {
            screens.Show(Asswipe.Client.Systems.Editor.MapEditorSystem.ScreenId);
            _editorCaptureStep = 1;
            _editorCaptureWaitFrames = 35;
            return;
        }
        if (--_editorCaptureWaitFrames > 0) return;

        switch (_editorCaptureStep)
        {
            case 1:
                // Verify fresh startup loads Sky.yml (NOT a flat NewMap arena!).
                Save("00_editor_startup_sky.png");
                editor.LoadFile(_editorCaptureMap ?? "Solar");
                _editorCaptureStep = 2;
                _editorCaptureWaitFrames = 45;
                break;
            case 2:
                Save("01_editor_solar_default.png");
                int arenaUid = FindStampUid("Arena");
                if (arenaUid != 0) editor.Select(arenaUid);
                editor.Handle("map:view-planet");
                _editorCaptureStep = 3;
                _editorCaptureWaitFrames = 14;
                break;
            case 3:
                Save("02_editor_planet_arena.png");
                int stationUid = FindStampUid("Station");
                if (stationUid != 0) editor.Select(stationUid);
                _editorCaptureStep = 4;
                _editorCaptureWaitFrames = 10;
                break;
            case 4:
                Save("03_editor_planet_station.png");
                editor.Handle("map:view-system");
                _editorCaptureStep = 5;
                _editorCaptureWaitFrames = 10;
                break;
            case 5:
                Save("04_editor_system.png");
                // Test planet-anchored PlayerSpawn + Inspector
                editor.Handle("map:view-planet");
                var spawnEnt = editor.Document.Entities.FirstOrDefault(x => proto.Has<Asswipe.Shared.Components.Maps.SpawnPointComponent>(x));
                if (spawnEnt != null)
                {
                    editor.Select(spawnEnt.Uid);
                    editor.Handle("map:spawn-lock-planet");
                }
                _editorCaptureStep = 6;
                _editorCaptureWaitFrames = 12;
                break;
            case 6:
                Save("05_editor_planet_spawn.png");
                // Focus the existing settlement in Solar.yml (town1) if present; otherwise create a starter town.
                {
                    var townEnt = editor.Document.Entities.FirstOrDefault(x => proto.Has<Asswipe.Shared.Components.Maps.SettlementComponent>(x));
                    if (townEnt != null)
                    {
                        editor.Select(townEnt.Uid);
                        editor.Handle("map:focus");
                    }
                    else
                    {
                        editor.CreateStarterSettlement(Asswipe.Shared.Components.Maps.SettlementStyle.Town);
                    }
                }
                Core.SystemRegistry.Profiler.Reset();
                _editorCaptureStep = 7;
                _editorCaptureWaitFrames = 90;
                break;
            case 7:
                Save("07_settlement_town_overview.png");
                // Frame the 4-way intersection hub & sidewalks of town1 (plus simulate brief panning for live CPU/GPU check)
                {
                    var townEnt = editor.Document.Entities.FirstOrDefault(x => proto.Has<Asswipe.Shared.Components.Maps.SettlementComponent>(x));
                    var settSys = IoCManager.Resolve<Asswipe.Client.Systems.Maps.SettlementSystem>();
                    if (townEnt != null && IoCManager.Resolve<Asswipe.Shared.Systems.Maps.MapPatchSystem>().EntityOf(townEnt.Uid) is var liveTown && liveTown != Arch.Core.Entity.Null && settSys.TryGetPlan(liveTown, out var plan) && plan.Hubs.Count > 0)
                    {
                        editor.Select(0); // clear gizmo so road/sidewalk caps are completely unobstructed!
                        editor.View.PreciseFocus = plan.Hubs[0].Position;
                    }
                }
                editor.View.Distance = 24f;
                editor.View.Pitch = 0.85f;
                editor.View.Yaw = 0.35f;
                Core.SystemRegistry.Profiler.Reset();
                _editorCaptureStep = 8;
                _editorCaptureWaitFrames = 60;
                break;
            case 8:
                Save("08_settlement_town_street.png");
                {
                    double gpuSum = 0;
                    Console.WriteLine("=== [EditorCapture] GPU Timers (ms) at Town Street View ===");
                    foreach (var (name, ms) in GpuTimers.Milliseconds.OrderByDescending(kv => kv.Value))
                    {
                        gpuSum += ms;
                        Console.WriteLine($"  GPU {name,-28} {ms,7:F3} ms");
                    }
                    Console.WriteLine($"  GPU {"TOTAL",-28} {gpuSum,7:F3} ms");
                    Console.WriteLine($"  RenderSplit: Begin={_renderBeginMs:F2}ms TLAS={SceneRayTracingManager.LastBuildMs:F2}ms Tick={_renderTickMs:F2}ms End={_renderEndMs:F2}ms");
                    var prof = Core.SystemRegistry.Profiler;
                    prof.ComputeAggregates();
                    Console.WriteLine("=== [EditorCapture] Top 15 CPU Systems (ms) ===");
                    foreach (var st in prof.Systems.OrderByDescending(s => s.AverageMs).Take(15))
                        Console.WriteLine($"  CPU {st.Name,-34} {st.Phase,-11} Avg={st.AverageMs,6:F3}ms Max={st.MaxMs,6:F3}ms");
                }
                // Frame the Town Square corner & hillside buildings!
                {
                    var townEnt = editor.Document.Entities.FirstOrDefault(x => proto.Has<Asswipe.Shared.Components.Maps.SettlementComponent>(x));
                    var settSys = IoCManager.Resolve<Asswipe.Client.Systems.Maps.SettlementSystem>();
                    if (townEnt != null && IoCManager.Resolve<Asswipe.Shared.Systems.Maps.MapPatchSystem>().EntityOf(townEnt.Uid) is var liveTown && liveTown != Arch.Core.Entity.Null && settSys.TryGetPlan(liveTown, out var plan))
                    {
                        var cornerHub = plan.Hubs.Count > 5 ? plan.Hubs[5] : plan.Hubs[^1];
                        editor.View.PreciseFocus = cornerHub.Position;
                        editor.View.Distance = 28f;
                        editor.View.Pitch = 0.72f;
                        editor.View.Yaw = -0.6f;
                    }
                }
                _editorCaptureStep = 9;
                _editorCaptureWaitFrames = 20;
                break;
            case 9:
                Save("09_settlement_square_corner.png");
                // Frame any side entrance or building gap to verify safe terrace & no cliff alleys!
                {
                    var townEnt = editor.Document.Entities.FirstOrDefault(x => proto.Has<Asswipe.Shared.Components.Maps.SettlementComponent>(x));
                    var settSys = IoCManager.Resolve<Asswipe.Client.Systems.Maps.SettlementSystem>();
                    if (townEnt != null && IoCManager.Resolve<Asswipe.Shared.Systems.Maps.MapPatchSystem>().EntityOf(townEnt.Uid) is var liveTown && liveTown != Arch.Core.Entity.Null && settSys.TryGetPlan(liveTown, out var plan))
                    {
                        var target = plan.Buildings.FirstOrDefault(b => b.SideDoor != null);
                        if (string.IsNullOrEmpty(target.LotKey) && plan.Buildings.Count > 0) target = plan.Buildings[0];
                        editor.View.PreciseFocus = target.Position;
                        editor.View.Distance = 22f;
                        editor.View.Pitch = 0.68f;
                        editor.View.Yaw = 1.1f;
                    }
                }
                _editorCaptureStep = 10;
                _editorCaptureWaitFrames = 20;
                break;
            case 10:
                Save("10_settlement_side_and_houses.png");
                // Audit PR #426 House Editor: pick a VillageCottage in town1 and open Edit House!
                {
                    var townEnt = editor.Document.Entities.FirstOrDefault(x => proto.Has<Asswipe.Shared.Components.Maps.SettlementComponent>(x));
                    var settSys = IoCManager.Resolve<Asswipe.Client.Systems.Maps.SettlementSystem>();
                    if (townEnt != null && IoCManager.Resolve<Asswipe.Shared.Systems.Maps.MapPatchSystem>().EntityOf(townEnt.Uid) is var liveTown && liveTown != Arch.Core.Entity.Null && settSys.TryGetPlan(liveTown, out var plan))
                    {
                        var picked = plan.Buildings.FirstOrDefault(b => b.BuildingId == "VillageCottage");
                        if (string.IsNullOrEmpty(picked.LotKey) && plan.Buildings.Count > 0) picked = plan.Buildings[0];
                        var facing = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, picked.Rotation);
                        var up = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, picked.Rotation);
                        var eye = picked.Position + new Silk.NET.Maths.Vector3D<double>(up.X * 3.0 + facing.X * 8.0, up.Y * 3.0 + facing.Y * 8.0, up.Z * 3.0 + facing.Z * 8.0);
                        if (editor.Pick(eye, System.Numerics.Vector3.Normalize(-facing - up * 0.1f), new System.Numerics.Vector2(-9999f), out int uid))
                        {
                            editor.Select(uid);
                            editor.Handle("map:house-edit");
                        }
                    }
                }
                _editorCaptureStep = 11;
                _editorCaptureWaitFrames = 20;
                break;
            case 11:
                Save("11_house_editor_open.png");
                // Switch the picked house design to Storybook crookedness + round-arched doors/windows + shutters!
                editor.SetProperty("Crookedness", Asswipe.Shared.Maps.HouseDesigns.Presets[^1].Name);
                {
                    var bProto = proto.TryIndex<Asswipe.Shared.Prototypes.Maps.SettlementBuildingPrototype>(editor.Houses.Id);
                    if (bProto != null)
                    {
                        foreach (var op in bProto.House.Openings)
                        {
                            op.Top = Asswipe.Shared.Prototypes.Maps.HouseTop.Round;
                            if (op.Kind == Asswipe.Shared.Prototypes.Maps.HouseOpeningKind.Window) op.Shutters = true;
                        }
                        IoCManager.Resolve<Asswipe.Client.Systems.Maps.SettlementSystem>().DesignChanged(bProto.ID);
                    }
                }
                editor.SetProperty("Edit", "Doors and windows");
                _editorCaptureStep = 12;
                _editorCaptureWaitFrames = 25;
                break;
            case 12:
                Save("12_house_editor_storybook_round.png");
                // Switch EVERY house design in town1 to Storybook + Round arches and measure full crooked-town GPU/CPU cost!
                editor.Handle("map:house-close");
                {
                    var settSys = IoCManager.Resolve<Asswipe.Client.Systems.Maps.SettlementSystem>();
                    foreach (var bp in proto.EnumeratePrototypes<Asswipe.Shared.Prototypes.Maps.SettlementBuildingPrototype>())
                    {
                        bp.House.Shape = Asswipe.Shared.Maps.HouseDesigns.WithSeed(Asswipe.Shared.Maps.HouseDesigns.Presets[^1].Shape, bp.House.Shape.Seed);
                        foreach (var op in bp.House.Openings)
                        {
                            op.Top = Asswipe.Shared.Prototypes.Maps.HouseTop.Round;
                            if (op.Kind == Asswipe.Shared.Prototypes.Maps.HouseOpeningKind.Window) op.Shutters = true;
                        }
                        settSys.DesignChanged(bp.ID);
                    }
                    var townEnt = editor.Document.Entities.FirstOrDefault(x => proto.Has<Asswipe.Shared.Components.Maps.SettlementComponent>(x));
                    if (townEnt != null && IoCManager.Resolve<Asswipe.Shared.Systems.Maps.MapPatchSystem>().EntityOf(townEnt.Uid) is var liveTown && liveTown != Arch.Core.Entity.Null && settSys.TryGetPlan(liveTown, out var plan) && plan.Hubs.Count > 0)
                    {
                        editor.Select(0);
                        editor.View.PreciseFocus = plan.Hubs[0].Position;
                        editor.View.Distance = 26f;
                        editor.View.Pitch = 0.52f;
                        editor.View.Yaw = 0.35f;
                    }
                }
                Core.SystemRegistry.Profiler.Reset();
                _editorCaptureStep = 13;
                _editorCaptureWaitFrames = 45;
                break;
            case 13:
                Save("13_house_editor_crooked_town.png");
                {
                    double gpuSum = 0;
                    Console.WriteLine("=== [EditorCapture] GPU Timers (ms) at FULL CROOKED STORYBOOK TOWN ===");
                    foreach (var (name, ms) in GpuTimers.Milliseconds.OrderByDescending(kv => kv.Value))
                    {
                        gpuSum += ms;
                        Console.WriteLine($"  GPU {name,-28} {ms,7:F3} ms");
                    }
                    Console.WriteLine($"  GPU {"TOTAL",-28} {gpuSum,7:F3} ms");
                }
                // Showcase PR #428's 5 new landmark buildings ("New Building" + "Start over as") on a spacious anchored lot!
                editor.Houses.Revert();
                {
                    var townEnt = editor.Document.Entities.FirstOrDefault(x => proto.Has<Asswipe.Shared.Components.Maps.SettlementComponent>(x));
                    var settSys = IoCManager.Resolve<Asswipe.Client.Systems.Maps.SettlementSystem>();
                    if (townEnt != null)
                    {
                        var liveTown = IoCManager.Resolve<Asswipe.Shared.Systems.Maps.MapPatchSystem>().EntityOf(townEnt.Uid);
                        if (liveTown != Arch.Core.Entity.Null && settSys.TryGetPlan(liveTown, out var plan) && plan.Buildings.Count > 0)
                        {
                            // Clear neighboring lots on the same road edge so 20-25 m landmarks (TownChurch, CastleKeep) fit cleanly!
                            var picked = plan.Buildings[^1];
                            var facing = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, picked.Rotation);
                            var up = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, picked.Rotation);
                            var eye = picked.Position + new Silk.NET.Maths.Vector3D<double>(up.X * 3.0 + facing.X * 8.0, up.Y * 3.0 + facing.Y * 8.0, up.Z * 3.0 + facing.Z * 8.0);
                            if (editor.Pick(eye, System.Numerics.Vector3.Normalize(-facing - up * 0.1f), new System.Numerics.Vector2(-9999f), out int uid))
                            {
                                editor.Select(uid);
                                editor.Handle("map:house-new");
                                editor.SetProperty("Edit", "Shape");
                                editor.SetProperty("Start over as", "Storybook Inn");
                            }
                            editor.View.Distance = 28f;
                            editor.View.Pitch = 0.25f;
                        }
                    }
                }
                _editorCaptureStep = 14;
                _editorCaptureWaitFrames = 30;
                break;
            case 14:
            case 15:
            case 16:
            case 17:
            case 18:
                {
                    string[] names = ["14_building_storybook_inn.png", "15_building_town_church.png", "16_building_clock_tower.png", "17_building_castle_keep.png", "18_building_town_hall.png"];
                    string[] next = ["Town Church", "Clock Tower", "Castle Keep", "Town Hall", ""];
                    float[] dists = [34f, 30f, 34f, 30f, 26f];
                    int idx = _editorCaptureStep - 14;
                    Save(names[idx]);
                    if (next[idx].Length > 0)
                    {
                        editor.SetProperty("Edit", "Shape");
                        editor.SetProperty("Start over as", next[idx]);
                        var townEnt = editor.Document.Entities.FirstOrDefault(x => proto.Has<Asswipe.Shared.Components.Maps.SettlementComponent>(x));
                        var settSys = IoCManager.Resolve<Asswipe.Client.Systems.Maps.SettlementSystem>();
                        if (townEnt != null)
                        {
                            var liveTown = IoCManager.Resolve<Asswipe.Shared.Systems.Maps.MapPatchSystem>().EntityOf(townEnt.Uid);
                            if (liveTown != Arch.Core.Entity.Null && settSys.TryGetPlan(liveTown, out var updated))
                            {
                                var lot = updated.Buildings.FirstOrDefault(b => b.BuildingId == editor.Houses.Id);
                                if (!string.IsNullOrEmpty(lot.LotKey))
                                {
                                    var up = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, lot.Rotation);
                                    editor.View.PreciseFocus = lot.Position + new Silk.NET.Maths.Vector3D<double>(up.X * (lot.Height * 0.42f), up.Y * (lot.Height * 0.42f), up.Z * (lot.Height * 0.42f));
                                }
                            }
                        }
                        editor.View.Distance = dists[idx];
                        editor.View.Pitch = 0.24f;
                        _editorCaptureStep++;
                        _editorCaptureWaitFrames = 30;
                    }
                    else
                    {
                        editor.Houses.Revert();
                        _editorCaptureDir = null;
                        RequestClose();
                    }
                }
                break;
        }
    }

    private void StepClothingCapture(VulkanSwapchain swapchain)
    {
        var screens = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.UiScreenSystem>();
        var shop = IoCManager.Resolve<Asswipe.Client.Systems.Editor.ClothingWorkshopSystem>();

        void Save(string name)
        {
            Directory.CreateDirectory(_clothingCaptureDir!);
            string path = Path.Combine(_clothingCaptureDir!, name);
            var img = swapchain.SwapchainImages[swapchain.ImageIndex];
            TextureManager.SaveSwapchainImageToPng(img, swapchain.Extent.Width, swapchain.Extent.Height, swapchain.ImageFormat, path);
            Console.WriteLine($"[ClothingCapture] Saved {Path.GetFullPath(path)}");
        }

        if (_clothingCaptureStep == 0)
        {
            screens.Show(Asswipe.Client.Systems.Editor.ClothingWorkshopSystem.ScreenId);
            _clothingCaptureStep = 1;
            _clothingCaptureWaitFrames = 25;
            return;
        }
        if (!shop.Ready || --_clothingCaptureWaitFrames > 0) return;

        switch (_clothingCaptureStep)
        {
            case 1:
                shop.Load("BlueJeans");
                shop.WearWith("WhiteTShirt");
                shop.View.Yaw = 0.35f;
                shop.View.Pitch = 0.14f;
                shop.View.Distance = 2.6f;
                _clothingCaptureStep = 2;
                _clothingCaptureWaitFrames = 20;
                break;
            case 2:
                Save("01_clothing_jeans_tshirt.png");
                shop.Load("FlaredJeans");
                shop.WearWith("TrouserBelt");
                shop.View.Yaw = -0.45f;
                shop.View.Pitch = 0.12f;
                shop.View.Distance = 2.6f;
                _clothingCaptureStep = 3;
                _clothingCaptureWaitFrames = 20;
                break;
            case 3:
                Save("02_clothing_flared_belt.png");
                shop.Load("MailHauberk");
                shop.WearWith("MailCoif");
                shop.View.Yaw = 0.40f;
                shop.View.Pitch = 0.14f;
                shop.View.Distance = 2.5f;
                _clothingCaptureStep = 4;
                _clothingCaptureWaitFrames = 20;
                break;
            case 4:
                Save("03_clothing_mail_hauberk_coif.png");
                shop.Load("HelmetOverCoif");
                shop.WearWith("Jumpsuit");
                shop.View.Yaw = -0.35f;
                shop.View.Pitch = 0.16f;
                shop.View.Distance = 2.4f;
                _clothingCaptureStep = 5;
                _clothingCaptureWaitFrames = 20;
                break;
            case 5:
                Save("04_clothing_helmet_over_coif.png");
                shop.Load("SwordBelt");
                shop.WearWith("BlueJeans");
                shop.View.Yaw = -0.55f;
                shop.View.Pitch = 0.14f;
                shop.View.Distance = 1.85f;
                _clothingCaptureStep = 6;
                _clothingCaptureWaitFrames = 20;
                break;
            case 6:
                Save("05_belt_sword.png");
                shop.Load("LeatherBelt");
                shop.WearWith("BlueJeans");
                shop.View.Yaw = 0.65f;
                shop.View.Pitch = 0.14f;
                shop.View.Distance = 1.85f;
                _clothingCaptureStep = 7;
                _clothingCaptureWaitFrames = 20;
                break;
            case 7:
                Save("06_belt_leather.png");
                shop.Load("GunBelt");
                shop.WearWith("BlueJeans");
                shop.View.Yaw = 0.50f;
                shop.View.Pitch = 0.14f;
                shop.View.Distance = 1.85f;
                _clothingCaptureStep = 8;
                _clothingCaptureWaitFrames = 20;
                break;
            case 8:
                Save("07_belt_gun.png");
                shop.Load("ToolBelt");
                shop.WearWith("BlueJeans");
                shop.View.Yaw = -0.50f;
                shop.View.Pitch = 0.14f;
                shop.View.Distance = 1.85f;
                _clothingCaptureStep = 9;
                _clothingCaptureWaitFrames = 20;
                break;
            case 9:
                Save("08_belt_tool.png");
                shop.Load("Bag");
                shop.WearWith("BlueJeans");
                shop.View.Yaw = -0.75f;
                shop.View.Pitch = 0.14f;
                shop.View.Distance = 1.85f;
                _clothingCaptureStep = 10;
                _clothingCaptureWaitFrames = 20;
                break;
            case 10:
                Save("09_belt_bag.png");
                // Showcase MGS Delta wet mud, dried mud, blood-over-mud, and porous cloth blood soaking on jeans + white shirt + skin!
                shop.Load("BlueJeans");
                shop.WearWith("WhiteTShirt");
                shop.View.Yaw = 0.25f;
                shop.View.Pitch = 0.12f;
                shop.View.Distance = 2.05f;
                _clothingCaptureStep = 11;
                _clothingCaptureWaitFrames = 18;
                break;
            case 11:
                {
                    var dmg = IoCManager.Resolve<Asswipe.Client.Systems.Body.BodyDamageSystem>();
                    Arch.Core.Entity body = Arch.Core.Entity.Null;
                    Core.World.Query(new Arch.Core.QueryDescription().WithAll<Asswipe.Shared.Components.Bones.SkinnedMeshComponent, Asswipe.Shared.Components.TransformComponent>()
                        .WithNone<Asswipe.Client.Components.WornClothComponent>(), (Arch.Core.Entity e) => { if (body == Arch.Core.Entity.Null) body = e; });
                    if (body != Arch.Core.Entity.Null && dmg.IsPaintable(body))
                    {
                        var bones = Asswipe.Shared.Engine.SkeletonHierarchy.BoneMap(body);
                        bool BoneAt(string n, out Silk.NET.Maths.Vector3D<double> p)
                        {
                            p = default;
                            if (!bones.TryGetValue(n, out var b) || !Asswipe.Shared.Engine.SkeletonHierarchy.IsAlive(b)) return false;
                            var wm = Asswipe.Shared.Engine.SkeletonHierarchy.ComputeWorldMatrix(b);
                            p = new Silk.NET.Maths.Vector3D<double>(wm.M41, wm.M42, wm.M43);
                            return true;
                        }
                        // Left thigh/knee + belly: heavy glossy WET MGS Delta swamp mud (Bottom=Mud + Top=Water)!
                        if (BoneAt("thigh.L", out var thL)) dmg.PaintWetMud(body, thL, 0.24f, 0.92f, 0.95f);
                        if (BoneAt("shin.L", out var shL)) dmg.PaintWetMud(body, shL, 0.22f, 0.88f, 0.90f);
                        if (BoneAt("hips", out var hips)) dmg.PaintWetMud(body, hips + new Silk.NET.Maths.Vector3D<double>(0.08, 0.06, 0.12), 0.22f, 0.85f, 0.90f);
                        // Right thigh + shoulder: DRIED cracked matte mud (Bottom=Mud, no Water)!
                        if (BoneAt("thigh.R", out var thR))
                        {
                            var dryMud = new[] { Asswipe.Client.Systems.Body.BodyDamageSystem.Stroke.BottomMud(0.24f, 0.88f) };
                            dmg.PaintHit(body, thR, 0.30f, dryMud);
                            dmg.PaintWornClothing(body, thR, thR, 0.36f, dryMud);
                        }
                        // Chest right side: light-to-saturated blood soaking into WhiteTShirt + blood streaming over mud on left chest!
                        if (BoneAt("chest", out var ch))
                        {
                            var chestBlood = new[] { Asswipe.Client.Systems.Body.BodyDamageSystem.Stroke.Blood(0.16f, 0.55f), Asswipe.Client.Systems.Body.BodyDamageSystem.Stroke.Blood(0.08f, 0.95f) };
                            dmg.PaintHit(body, ch + new Silk.NET.Maths.Vector3D<double>(-0.10, 0.04, 0.12), 0.30f, chestBlood);
                            dmg.PaintWornClothing(body, ch + new Silk.NET.Maths.Vector3D<double>(-0.10, 0.04, 0.12), ch + new Silk.NET.Maths.Vector3D<double>(-0.10, 0.04, 0.12), 0.36f, chestBlood);
                            // Left chest/shoulder: mud underneath + bright red blood layered ON TOP!
                            var mudUnder = new[] { Asswipe.Client.Systems.Body.BodyDamageSystem.Stroke.BottomMud(0.20f, 0.85f) };
                            var bloodOver = new[] { Asswipe.Client.Systems.Body.BodyDamageSystem.Stroke.Blood(0.10f, 0.90f) };
                            var spot = ch + new Silk.NET.Maths.Vector3D<double>(0.12, 0.08, 0.10);
                            dmg.PaintHit(body, spot, 0.30f, mudUnder);
                            dmg.PaintWornClothing(body, spot, spot, 0.36f, mudUnder);
                            dmg.PaintHit(body, spot, 0.30f, bloodOver);
                            dmg.PaintWornClothing(body, spot, spot, 0.36f, bloodOver);
                        }
                        // Forearm.L: wet mud on bare skin!
                        if (BoneAt("forearm.L", out var faL)) dmg.PaintWetMud(body, faL, 0.18f, 0.90f, 0.95f);
                    }
                }
                _clothingCaptureStep = 12;
                _clothingCaptureWaitFrames = 12;
                break;
            case 12:
                Save("10_mud_blood_cloth_verify.png");
                _clothingCaptureDir = null;
                RequestClose();
                break;
        }
    }

    private void StepPlantCapture(VulkanSwapchain swapchain)
    {
        var screens = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.UiScreenSystem>();
        var ed = IoCManager.Resolve<Asswipe.Client.Systems.Editor.PlantEditorSystem>();
        var sp = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.SinglePlayerSystem>();

        void Save(string name)
        {
            Directory.CreateDirectory(_plantCaptureDir!);
            string path = Path.Combine(_plantCaptureDir!, name);
            var img = swapchain.SwapchainImages[swapchain.ImageIndex];
            TextureManager.SaveSwapchainImageToPng(img, swapchain.Extent.Width, swapchain.Extent.Height, swapchain.ImageFormat, path);
            Console.WriteLine($"[PlantCapture] Saved {Path.GetFullPath(path)}");
        }

        if (_plantCaptureStep == 0)
        {
            screens.Show(Asswipe.Client.Systems.Editor.PlantEditorSystem.ScreenId);
            _plantCaptureStep = 1;
            _plantCaptureWaitFrames = 18;
            return;
        }
        if (--_plantCaptureWaitFrames > 0) return;

        switch (_plantCaptureStep)
        {
            case 1:
                ed.Load("OakTree");
                _plantCaptureStep = 2;
                _plantCaptureWaitFrames = 14;
                break;
            case 2:
                Save("01_plant_editor_oak.png");
                ed.Load("PineTree");
                _plantCaptureStep = 3;
                _plantCaptureWaitFrames = 14;
                break;
            case 3:
                Save("02_plant_editor_pine.png");
                ed.Load("PalmTree");
                _plantCaptureStep = 31;
                _plantCaptureWaitFrames = 14;
                break;
            case 31:
                Save("03_plant_editor_palm.png");
                ed.Load("JungleTree");
                _plantCaptureStep = 32;
                _plantCaptureWaitFrames = 14;
                break;
            case 32:
                Save("04_plant_editor_jungle_tree.png");
                ed.Load("BirchTree");
                _plantCaptureStep = 33;
                _plantCaptureWaitFrames = 14;
                break;
            case 33:
                Save("05_plant_editor_birch.png");
                screens.Show(string.Empty);
                sp.Play("Solar");
                _plantCaptureStep = 4;
                _plantCaptureWaitFrames = 38;
                break;
            case 4:
            {
                var proto = IoCManager.Resolve<Asswipe.Shared.YAML.PrototypeManager>();
                var gSys = IoCManager.Resolve<Asswipe.Shared.Systems.Ground.GroundSystem>();
                var player = sp.PlayerEntity;
                if (player != Arch.Core.Entity.Null && Core.World.IsAlive(player))
                {
                    var pt = Core.World.Get<Asswipe.Shared.Components.TransformComponent>(player);
                    var pPos = pt.Position;
                    var planet = gSys.Nearest(pPos, out var pFrame);
                    var up = planet != Arch.Core.Entity.Null
                        ? Silk.NET.Maths.Vector3D.Normalize(pFrame.Out(Silk.NET.Maths.Vector3D.Normalize(pFrame.In(pPos))) - pFrame.Out(Silk.NET.Maths.Vector3D<double>.Zero))
                        : new Silk.NET.Maths.Vector3D<double>(0, 1, 0);
                    var upF = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3((float)up.X, (float)up.Y, (float)up.Z));
                    var fwdF = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, pt.Rotation));
                    fwdF = System.Numerics.Vector3.Normalize(fwdF - upF * System.Numerics.Vector3.Dot(fwdF, upF));
                    var rightF = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(upF, fwdF));
                    float dotUp = Math.Clamp(System.Numerics.Vector3.Dot(System.Numerics.Vector3.UnitY, upF), -1f, 1f);
                    var axUp = System.Numerics.Vector3.Cross(System.Numerics.Vector3.UnitY, upF);
                    var alignUp = axUp.LengthSquared() > 1e-8f
                        ? System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.Normalize(axUp), MathF.Acos(dotUp)))
                        : (dotUp < 0f ? System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX, MathF.PI) : System.Numerics.Quaternion.Identity);

                    // Place all 5 Plant Editor species cleanly around the clothed player on the planet surface!
                    var showcase = new (string Id, float Fwd, float Right)[]
                    {
                        ("JungleTree", 7.0f, -3.2f),
                        ("JunglePalm", 7.5f, 3.4f),
                        ("JungleBush", 4.6f, -1.6f),
                        ("PurpleFlower", 3.6f, 0.8f),
                        ("CurlyVine", 5.2f, 1.9f),
                    };
                    var pComp = planet != Arch.Core.Entity.Null ? Core.World.Get<Asswipe.Shared.Components.Planet.PlanetComponent>(planet) : default;
                    var g = planet != Arch.Core.Entity.Null ? gSys.Soon(pComp) : null;
                    foreach (var (id, f, r) in showcase)
                    {
                        var e = proto.SpawnFromPrototype(id);
                        if (e == Arch.Core.Entity.Null) continue;
                        var off = fwdF * f + rightF * r;
                        var wPos = pPos + new Silk.NET.Maths.Vector3D<double>(off.X, off.Y, off.Z);
                        if (g != null)
                        {
                            var dir = Silk.NET.Maths.Vector3D.Normalize(pFrame.In(wPos));
                            wPos = pFrame.Out(dir * (g.Radius + g.At(dir).Height));
                        }
                        ref var tr = ref Core.World.Get<Asswipe.Shared.Components.TransformComponent>(e);
                        tr.Position = wPos;
                        tr.Rotation = alignUp;
                        tr.Scale = System.Numerics.Vector3.One;
                        tr.WorldMatrix = tr.LocalMatrix;
                    }
                    // Aim camera slightly back & side to frame both the clothed player and all 5 plants
                    if (player.Has<Asswipe.Shared.Components.Player.AimComponent>())
                    {
                        ref var ac = ref player.Get<Asswipe.Shared.Components.Player.AimComponent>();
                        ac.Pitch = -0.10f;
                    }
                }
                _plantCaptureStep = 5;
                _plantCaptureWaitFrames = 22;
                break;
            }
            case 5:
                Save("03_ingame_plants_and_clothes.png");
                // Now jump into a dense procedural forest / rainforest biome on Solar!
                {
                    var gSys = IoCManager.Resolve<Asswipe.Shared.Systems.Ground.GroundSystem>();
                    var proto = IoCManager.Resolve<Asswipe.Shared.YAML.PrototypeManager>();
                    var eyeNow = Asswipe.Client.Context.RenderFrameContext.Eye;
                    var planet = gSys.Nearest(eyeNow, out var pFrame);
                    if (planet != Arch.Core.Entity.Null)
                    {
                        var pComp = Core.World.Get<Asswipe.Shared.Components.Planet.PlanetComponent>(planet);
                        var g = gSys.Soon(pComp);
                        if (g != null)
                        {
                            var biomes = pComp.BiomeList.Select(id => proto.TryIndex<Asswipe.Shared.Prototypes.BiomePrototype>(id.Id!)).Where(b => b != null).Cast<Asswipe.Shared.Prototypes.BiomePrototype>().ToArray();
                            double seaM = g.SeaLevelMeters;
                            var startDir = Silk.NET.Maths.Vector3D.Normalize(pFrame.In(eyeNow));
                            var refAx = Math.Abs(startDir.Y) < 0.92 ? new Silk.NET.Maths.Vector3D<double>(0, 1, 0) : new Silk.NET.Maths.Vector3D<double>(1, 0, 0);
                            var tU = Silk.NET.Maths.Vector3D.Normalize(Silk.NET.Maths.Vector3D.Cross(refAx, startDir));
                            var tV = Silk.NET.Maths.Vector3D.Cross(startDir, tU);
                            bool found = false;
                            Silk.NET.Maths.Vector3D<double> bestDir = startDir;
                            double bestH = 0;
                            for (int ring = 1; ring <= 48 && !found; ring++)
                            {
                                double angDist = (ring * 120.0) / g.Radius;
                                int steps = Math.Max(16, ring * 6);
                                for (int s = 0; s < steps; s++)
                                {
                                    double a = s * (Math.PI * 2.0) / steps;
                                    var candDir = Silk.NET.Maths.Vector3D.Normalize(startDir + (tU * Math.Cos(a) + tV * Math.Sin(a)) * angDist);
                                    var gp = g.At(candDir);
                                    if (gp.Height < seaM + 5.0) continue;
                                    Asswipe.Shared.Prototypes.BiomePrototype? nearest = null;
                                    float bestD2 = float.MaxValue;
                                    foreach (var b in biomes)
                                    {
                                        float tn = Math.Clamp((b.Temperature + 150f) / 300f, 0f, 1f);
                                        float dr = gp.Rain - b.Precipitation, dt = gp.Warmth - tn;
                                        float d2 = dr * dr + dt * dt;
                                        if (d2 < bestD2) { bestD2 = d2; nearest = b; }
                                    }
                                    if (nearest != null && (nearest.ID.Contains("rainforest", StringComparison.OrdinalIgnoreCase) || nearest.ID.Contains("forest", StringComparison.OrdinalIgnoreCase) || nearest.Ground == Asswipe.Shared.Prototypes.GroundLayer.LeafLitter))
                                    {
                                        var deeper = Silk.NET.Maths.Vector3D.Normalize(startDir + (tU * Math.Cos(a) + tV * Math.Sin(a)) * ((ring * 120.0 + 260.0) / g.Radius));
                                        var gpDeep = g.At(deeper);
                                        bestDir = gpDeep.Height >= seaM + 5.0 ? deeper : candDir;
                                        bestH = gpDeep.Height >= seaM + 5.0 ? gpDeep.Height : gp.Height;
                                        Console.WriteLine($"[PlantCapture] Teleported into biome '{nearest.ID}'");
                                        found = true;
                                        break;
                                    }
                                }
                            }
                            if (found && sp.PlayerEntity != Arch.Core.Entity.Null && Core.World.IsAlive(sp.PlayerEntity))
                            {
                                var targetPos = pFrame.Out(bestDir * (g.Radius + bestH + 1.5));
                                ref var tr = ref Core.World.Get<Asswipe.Shared.Components.TransformComponent>(sp.PlayerEntity);
                                tr.Position = targetPos;
                                tr.WorldMatrix = tr.LocalMatrix;
                                if (!Core.World.Has<Asswipe.Shared.Components.TransformDirtyComponent>(sp.PlayerEntity))
                                    Core.World.Add(sp.PlayerEntity, new Asswipe.Shared.Components.TransformDirtyComponent());
                            }
                        }
                    }
                }
                _plantCaptureStep = 6;
                _plantCaptureWaitFrames = 32;
                break;
            case 6:
                Save("04_ingame_forest_biome.png");
                _plantCaptureDir = null;
                RequestClose();
                break;
        }
    }

    private void StepFurOverlayCapture(VulkanSwapchain swapchain)
    {
        var screens = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.UiScreenSystem>();
        var parts = IoCManager.Resolve<Asswipe.Client.Systems.Editor.CreaturePartsSystem>();
        var paint = IoCManager.Resolve<Asswipe.Client.Systems.Editor.CreaturePaintSystem>();
        var ce = IoCManager.Resolve<Asswipe.Client.Systems.Editor.CreatureEditorSystem>();
        var plantEd = IoCManager.Resolve<Asswipe.Client.Systems.Editor.PlantEditorSystem>();
        var overlay = IoCManager.Resolve<Asswipe.Client.Systems.Diagnostics.DebugOverlaySystem>();
        var sp = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.SinglePlayerSystem>();

        void Save(string name)
        {
            Directory.CreateDirectory(_furOverlayCaptureDir!);
            string path = Path.Combine(_furOverlayCaptureDir!, name);
            var img = swapchain.SwapchainImages[swapchain.ImageIndex];
            TextureManager.SaveSwapchainImageToPng(img, swapchain.Extent.Width, swapchain.Extent.Height, swapchain.ImageFormat, path);
            Console.WriteLine($"[FurOverlayCapture] Saved {Path.GetFullPath(path)}");
        }

        if (_furOverlayCaptureStep == 0)
        {
            ce.OpensWith = "WoollyCrawler";
            screens.Show(Asswipe.Client.Systems.Editor.CreaturePartsSystem.ScreenId);
            _furOverlayCaptureStep = 1;
            _furOverlayCaptureWaitFrames = 24;
            return;
        }
        if (--_furOverlayCaptureWaitFrames > 0) return;

        switch (_furOverlayCaptureStep)
        {
            case 1:
                if (!parts.Settled) return;
                parts.Select(null);
                parts.View.Yaw = 0.65f;
                parts.View.Pitch = 0.22f;
                parts.View.Distance = 2.05f;
                _furOverlayCaptureStep = 2;
                _furOverlayCaptureWaitFrames = 14;
                break;
            case 2:
                Save("01_woolly_crawler_editor.png");
                parts.View.Yaw = 0.35f;
                parts.View.Pitch = 0.16f;
                parts.View.Distance = 1.10f;
                _furOverlayCaptureStep = 3;
                _furOverlayCaptureWaitFrames = 14;
                break;
            case 3:
                Save("02_woolly_crawler_closeup.png");
                // Layer procedural WolfRuff hair cards over WoollyCrawler's combed fur!
                parts.Select(null);
                parts.Assembly.Creature.Hair = Asswipe.Shared.Prototypes.Body.CreatureHair.FromPreset(Asswipe.Shared.Prototypes.Body.HairCardPreset.WolfRuff);
                paint.Handle("fur:preset");
                parts.View.Yaw = 0.72f;
                parts.View.Pitch = 0.24f;
                parts.View.Distance = 1.65f;
                _furOverlayCaptureStep = 4;
                _furOverlayCaptureWaitFrames = 20;
                break;
            case 4:
                if (!parts.Settled) return;
                Save("03_woolly_crawler_shaggy_wolfruff.png");
                // Open Plant Editor on OakTree with skeletal foliage wind-bone overlay enabled!
                screens.Show(Asswipe.Client.Systems.Editor.PlantEditorSystem.ScreenId);
                overlay.Layers |= Asswipe.Client.Systems.Diagnostics.DebugOverlayLayers.Foliage;
                _furOverlayCaptureStep = 5;
                _furOverlayCaptureWaitFrames = 18;
                break;
            case 5:
                plantEd.Load("OakTree");
                _furOverlayCaptureStep = 6;
                _furOverlayCaptureWaitFrames = 16;
                break;
            case 6:
                Save("04_oak_foliage_bones_overlay.png");
                plantEd.Load("JungleTree");
                _furOverlayCaptureStep = 7;
                _furOverlayCaptureWaitFrames = 16;
                break;
            case 7:
                Save("05_jungle_foliage_bones_overlay.png");
                // Spawn into Solar with foliage wind-bone overlay active and place nearby trees!
                screens.Show(string.Empty);
                sp.Play("Solar");
                _furOverlayCaptureStep = 8;
                _furOverlayCaptureWaitFrames = 38;
                break;
            case 8:
            {
                var proto = IoCManager.Resolve<Asswipe.Shared.YAML.PrototypeManager>();
                var gSys = IoCManager.Resolve<Asswipe.Shared.Systems.Ground.GroundSystem>();
                var player = sp.PlayerEntity;
                if (player != Arch.Core.Entity.Null && Core.World.IsAlive(player))
                {
                    var pt = Core.World.Get<Asswipe.Shared.Components.TransformComponent>(player);
                    var pPos = pt.Position;
                    var planet = gSys.Nearest(pPos, out var pFrame);
                    var up = planet != Arch.Core.Entity.Null
                        ? Silk.NET.Maths.Vector3D.Normalize(pFrame.Out(Silk.NET.Maths.Vector3D.Normalize(pFrame.In(pPos))) - pFrame.Out(Silk.NET.Maths.Vector3D<double>.Zero))
                        : new Silk.NET.Maths.Vector3D<double>(0, 1, 0);
                    var upF = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3((float)up.X, (float)up.Y, (float)up.Z));
                    var fwdF = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, pt.Rotation));
                    fwdF = System.Numerics.Vector3.Normalize(fwdF - upF * System.Numerics.Vector3.Dot(fwdF, upF));
                    var rightF = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(upF, fwdF));
                    float dotUp = Math.Clamp(System.Numerics.Vector3.Dot(System.Numerics.Vector3.UnitY, upF), -1f, 1f);
                    var axUp = System.Numerics.Vector3.Cross(System.Numerics.Vector3.UnitY, upF);
                    var alignUp = axUp.LengthSquared() > 1e-8f
                        ? System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.Normalize(axUp), MathF.Acos(dotUp)))
                        : (dotUp < 0f ? System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX, MathF.PI) : System.Numerics.Quaternion.Identity);
                    var pComp = planet != Arch.Core.Entity.Null ? Core.World.Get<Asswipe.Shared.Components.Planet.PlanetComponent>(planet) : default;
                    var g = planet != Arch.Core.Entity.Null ? gSys.Soon(pComp) : null;
                    foreach (var (id, f, r) in new[] { ("OakTree", 7.5f, -2.8f), ("BirchTree", 8.0f, 3.0f) })
                    {
                        var e = proto.SpawnFromPrototype(id);
                        if (e == Arch.Core.Entity.Null) continue;
                        var off = fwdF * f + rightF * r;
                        var wPos = pPos + new Silk.NET.Maths.Vector3D<double>(off.X, off.Y, off.Z);
                        if (g != null)
                        {
                            var dir = Silk.NET.Maths.Vector3D.Normalize(pFrame.In(wPos));
                            wPos = pFrame.Out(dir * (g.Radius + g.At(dir).Height));
                        }
                        ref var tr = ref Core.World.Get<Asswipe.Shared.Components.TransformComponent>(e);
                        tr.Position = wPos;
                        tr.Rotation = alignUp;
                        tr.Scale = System.Numerics.Vector3.One;
                        tr.WorldMatrix = tr.LocalMatrix;
                    }
                    // Also spawn a live WoollyCrawler cleanly in front-right of the player in daylight!
                    var crawler = proto.SpawnFromPrototype("WoollyCrawler");
                    if (crawler != Arch.Core.Entity.Null)
                    {
                        var off = fwdF * 3.8f - rightF * 1.5f;
                        var wPos = pPos + new Silk.NET.Maths.Vector3D<double>(off.X, off.Y, off.Z);
                        if (g != null)
                        {
                            var dir = Silk.NET.Maths.Vector3D.Normalize(pFrame.In(wPos));
                            wPos = pFrame.Out(dir * (g.Radius + g.At(dir).Height + 0.15));
                        }
                        ref var tr = ref Core.World.Get<Asswipe.Shared.Components.TransformComponent>(crawler);
                        tr.Position = wPos;
                        tr.Rotation = System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.CreateFromAxisAngle(upF, 1.15f) * alignUp);
                        tr.WorldMatrix = tr.LocalMatrix;
                    }
                }
                _furOverlayCaptureStep = 9;
                _furOverlayCaptureWaitFrames = 24;
                break;
            }
            case 9:
                Save("06_ingame_fur_and_foliage_bones.png");
                overlay.Layers &= ~Asswipe.Client.Systems.Diagnostics.DebugOverlayLayers.Foliage;
                // Swing camera around to front-3/4 close-up of the player to inspect procedural ShaggyHair & LongHair!
                if (sp.PlayerEntity != Arch.Core.Entity.Null && Core.World.IsAlive(sp.PlayerEntity))
                {
                    if (sp.PlayerEntity.Has<Asswipe.Shared.Components.Player.AimComponent>())
                    {
                        ref var ac = ref sp.PlayerEntity.Get<Asswipe.Shared.Components.Player.AimComponent>();
                        ac.Yaw += 2.65f;
                        ac.Pitch = 0.08f;
                    }
                    if (sp.PlayerEntity.Has<Asswipe.Shared.Components.Player.CharacterRigComponent>())
                    {
                        ref var rig = ref sp.PlayerEntity.Get<Asswipe.Shared.Components.Player.CharacterRigComponent>();
                        rig.PoleLength = 1.15f;
                        rig.ShoulderOffset = 0.12f;
                        rig.PoleHeight = 1.62f;
                    }
                }
                _furOverlayCaptureStep = 10;
                _furOverlayCaptureWaitFrames = 22;
                break;
            case 10:
                Save("07_human_hair_shaggy.png");
                if (sp.PlayerEntity != Arch.Core.Entity.Null && Core.World.IsAlive(sp.PlayerEntity))
                {
                    var hairSys = IoCManager.Resolve<Asswipe.Client.Systems.MeshSetup.HairCardSystem>();
                    hairSys.ApplyPreset(sp.PlayerEntity, Asswipe.Shared.Prototypes.Body.HairCardPreset.LongHair);
                }
                _furOverlayCaptureStep = 11;
                _furOverlayCaptureWaitFrames = 18;
                break;
            case 11:
                Save("08_human_hair_long.png");
                _furOverlayCaptureDir = null;
                RequestClose();
                break;
        }
    }

    private void StepAnimRefCapture(VulkanSwapchain swapchain)
    {
        var proto = IoCManager.Resolve<Asswipe.Shared.YAML.PrototypeManager>();
        if (string.IsNullOrWhiteSpace(_animCaptureSuiteId)
            || proto.TryIndex<Asswipe.Shared.Prototypes.Animation.AnimCaptureSuitePrototype>(_animCaptureSuiteId) is not { } suite
            || suite.Shots.Count == 0)
        {
            Console.WriteLine($"[AnimCapture] Unknown or empty animCaptureSuite prototype '{_animCaptureSuiteId}'.");
            _animCaptureDir = null;
            RequestClose();
            return;
        }

        var screens = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.UiScreenSystem>();
        var editor = IoCManager.Resolve<Asswipe.Client.Systems.Editor.ProceduralEditorSystem>();
        int waitPerShot = Math.Max(2, suite.WaitFrames);
        if (!_animCaptureOpened)
        {
            _animCaptureOpened = true;
            Directory.CreateDirectory(_animCaptureDir!);
            screens.Show(Asswipe.Client.Systems.Editor.ProceduralEditorSystem.ScreenId);
            _animCaptureWaitFrames = waitPerShot;
            return;
        }
        if (screens.CurrentScreen != Asswipe.Client.Systems.Editor.ProceduralEditorSystem.ScreenId)
        {
            screens.Show(Asswipe.Client.Systems.Editor.ProceduralEditorSystem.ScreenId);
            return;
        }
        if (!editor.IsReadyForCapture) return;

        if (_animCaptureStep >= suite.Shots.Count)
        {
            _animCaptureDir = null;
            RequestClose();
            return;
        }

        var s = suite.Shots[_animCaptureStep];
        if (!Enum.TryParse<Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode>(s.Mode, ignoreCase: true, out var mode))
            mode = Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Idle;
        if (_animCaptureWaitFrames == waitPerShot)
        {
            editor.SetCapturePose(mode, s.Yaw, s.Pitch, s.Dist, s.Focus, s.Phase, s.ActionT, hideUi: true, forcedLeadSign: s.Lead);
        }
        if (--_animCaptureWaitFrames <= 0)
        {
            string outFile = Path.Combine(_animCaptureDir!, $"{s.Name}.png");
            try
            {
                var img = swapchain.SwapchainImages[swapchain.ImageIndex];
                TextureManager.SaveSwapchainImageToPng(img, swapchain.Extent.Width, swapchain.Extent.Height, swapchain.ImageFormat, outFile);
                Console.WriteLine($"[AnimRefCapture] Saved {s.Name}.png | {editor.CaptureDiagSummary()}");
            }
            catch (Exception ex)
            {
                LogError($"[AnimRefCapture] Failed to save '{outFile}': {ex.Message}");
            }
            _animCaptureStep++;
            _animCaptureWaitFrames = waitPerShot;
            if (_animCaptureStep >= suite.Shots.Count)
            {
                _animCaptureDir = null;
                RequestClose();
            }
        }
    }

    private void StepDialogueCapture(VulkanSwapchain swapchain)
    {
        var sp = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.SinglePlayerSystem>();
        var dlg = IoCManager.Resolve<Asswipe.Client.Systems.Dialogue.TopicDialogueSystem>();

        void Save(string name)
        {
            Directory.CreateDirectory(_dialogueCaptureDir!);
            string path = Path.Combine(_dialogueCaptureDir!, name);
            var img = swapchain.SwapchainImages[swapchain.ImageIndex];
            TextureManager.SaveSwapchainImageToPng(img, swapchain.Extent.Width, swapchain.Extent.Height, swapchain.ImageFormat, path);
            Console.WriteLine($"[DialogueCapture] Saved {Path.GetFullPath(path)}");
        }

        if (_dialogueCaptureStep == 0)
        {
            sp.Play("Solar");
            _dialogueCaptureStep = 1;
            _dialogueCaptureWaitFrames = 28;
            return;
        }
        if (--_dialogueCaptureWaitFrames > 0) return;

        switch (_dialogueCaptureStep)
        {
            case 1:
            {
                // Spawn a talkable NPC right in front of the player in town
                var player = sp.PlayerEntity;
                if (player.IsAlive() && player.Has<Asswipe.Shared.Components.TransformComponent>())
                {
                    var pt = player.Get<Asswipe.Shared.Components.TransformComponent>();
                    var pm = player.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>();
                    var up = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, pt.Rotation);
                    var fwd = Asswipe.Shared.Systems.Movement.CombatMovementSystem.Forward(up, pm.Yaw);
                    var right = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(fwd, up));
                    // Place NPC slightly to the left of center so he stands clearly visible next to the dialogue box!
                    var offset = fwd * 2.4f - right * 1.15f;
                    var npcPos = pt.Position + new Silk.NET.Maths.Vector3D<double>(offset.X, offset.Y, offset.Z);

                    // Ensure starter topics + sample lines exist even if launched without --game
                    var pmgr = Core.PrototypeManager;
                    if (pmgr.TryIndex<Asswipe.Shared.Dialogue.DialogueTopicPrototype>("City Gate") == null)
                    {
                        pmgr.RegisterDataPrototype(new Asswipe.Shared.Dialogue.DialogueTopicPrototype { ID = "City Gate", DisplayName = "City Gate", StartingKnown = true });
                        pmgr.RegisterDataPrototype(new Asswipe.Shared.Dialogue.DialogueTopicPrototype { ID = "Island 2", DisplayName = "Island 2", StartingKnown = true });
                        pmgr.RegisterDataPrototype(new Asswipe.Shared.Dialogue.DialogueTopicPrototype { ID = "Manila folder", DisplayName = "Manila folder", StartingKnown = true });
                        pmgr.RegisterDataPrototype(new Asswipe.Shared.Dialogue.DialogueTopicPrototype { ID = "Pawn Broker", DisplayName = "Pawn Broker", StartingKnown = false });
                        pmgr.RegisterDataPrototype(new Asswipe.Shared.Dialogue.DialogueTopicPrototype { ID = "wind charts", DisplayName = "wind charts", StartingKnown = false });
                    }

                    var npc = Core.SpawnFromPrototype("PlayerCharacter");
                    if (npc.IsAlive())
                    {
                        if (npc.Has<Asswipe.Shared.Components.TransformComponent>())
                        {
                            ref var nt = ref npc.Get<Asswipe.Shared.Components.TransformComponent>();
                            nt.Position = npcPos;
                            nt.Rotation = pt.Rotation;
                        }
                        if (npc.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>())
                        {
                            ref var nm = ref npc.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>();
                            nm.PlayerControlled = false;
                            nm.Yaw = Asswipe.Shared.Movement.LaneMath.WrapAngle(pm.Yaw + MathF.PI);
                        }
                        var npcDlg = new Asswipe.Shared.Dialogue.DialogueNpcComponent
                        {
                            NpcId = "CityGateGuard",
                            DisplayName = "City Gate Guard",
                            Faction = "Guards",
                            Disposition = 45,
                            CurrentState = "DEFAULT",
                            LocalTopics = new List<string> { "City Gate", "Pawn Broker" }
                        };
                        if (npc.Has<Asswipe.Shared.Dialogue.DialogueNpcComponent>()) npc.Set(npcDlg);
                        else Core.World.Add(npc, npcDlg);

                        _dialogueCaptureNpc = npc;
                        dlg.OpenConversation(player, npc);
                    }
                }
                _dialogueCaptureStep = 2;
                _dialogueCaptureWaitFrames = 14;
                break;
            }
            case 2:
                Save("01_dialogue_greeting.png");
                dlg.SelectChoice("GATE_PAWN");
                _dialogueCaptureStep = 3;
                _dialogueCaptureWaitFrames = 10;
                break;
            case 3:
                Save("02_dialogue_choice_and_links.png");
                _dialogueCaptureDir = null;
                RequestClose();
                break;
        }
    }

    protected virtual void OnStartup() { }
    protected virtual void OnUpdate(float deltaTime) { }
    protected virtual void OnShutdown() { }
    public void Dispose() => RequestClose();
}
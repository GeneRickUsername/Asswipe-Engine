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

    private string? _animCaptureDir;
    private bool _animCaptureCycles;
    private bool _animCaptureSwim;
    private bool _animCaptureAir;
    private bool _animCaptureCombat;
    private bool _animCaptureWeaponHandling;
    private bool _animCaptureOpened;
    private int _animCaptureStep;
    private int _animCaptureWaitFrames;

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
    public void ConfigureScreenshot(string mapId, string outPath, int frames = 45)
    {
        _screenshotMap = mapId;
        _screenshotOutPath = outPath;
        _screenshotRemainingFrames = Math.Max(2, frames);
        _screenshotMapLoaded = false;
    }

    public void ConfigureAnimRefCapture(string outDir, bool cyclesMode = false, bool swimMode = false, bool airMode = false, bool combatMode = false, bool weaponHandlingMode = false)
    {
        _animCaptureDir = outDir;
        _animCaptureCycles = cyclesMode;
        _animCaptureSwim = swimMode;
        _animCaptureAir = airMode;
        _animCaptureCombat = combatMode;
        _animCaptureWeaponHandling = weaponHandlingMode;
        _animCaptureOpened = false;
        _animCaptureStep = 0;
        _animCaptureWaitFrames = (cyclesMode || swimMode || airMode || combatMode || weaponHandlingMode) ? 18 : 35;
    }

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

                // Frame throttling / CPU yield (skip artificial 60 FPS sleep during --bench300 so true uncapped FPS is measured)
                if (_benchMap == null)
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
        long tr0 = Stopwatch.GetTimestamp();
        if (!swapchain.BeginFrame(out CommandBuffer cmd)) return;
        _renderBeginMs = Stopwatch.GetElapsedTime(tr0).TotalMilliseconds;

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

        long tr1 = Stopwatch.GetTimestamp();
        Core.TickRender(deltaTime);

        // Screen-space overlays (widgets) composite on top of the lit swapchain image
        Core.TickOverlay(deltaTime);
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
                var sp = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.SinglePlayerSystem>();
                if (!sp.Play(_screenshotMap))
                    LogError($"[Screenshot] Failed to load map '{_screenshotMap}': {sp.LastError}");
            }
            else if (--_screenshotRemainingFrames <= 0)
            {
                try
                {
                    var img = swapchain.SwapchainImages[swapchain.ImageIndex];
                    TextureManager.SaveSwapchainImageToPng(img, swapchain.Extent.Width, swapchain.Extent.Height, swapchain.ImageFormat, _screenshotOutPath);
                    Console.WriteLine($"Saved screenshot to {Path.GetFullPath(_screenshotOutPath)}");
                }
                catch (Exception ex)
                {
                    LogError($"[Screenshot] Failed to save '{_screenshotOutPath}': {ex.Message}");
                }
                _screenshotOutPath = null;
                RequestClose();
            }
        }

        if (_animCaptureDir != null)
        {
            StepAnimRefCapture(swapchain);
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

    private void StepAnimRefCapture(VulkanSwapchain swapchain)
    {
        var screens = IoCManager.Resolve<Asswipe.Client.Systems.UI.Screens.UiScreenSystem>();
        var editor = IoCManager.Resolve<Asswipe.Client.Systems.Editor.ProceduralEditorSystem>();
        int waitPerShot = (_animCaptureCycles || _animCaptureSwim || _animCaptureAir || _animCaptureCombat) ? 18 : 35;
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

        // Clean reference-angle-matched shots (air 6-phase strips, swim 6-phase strips, 4-phase gait strips, or single refs):
        (string Name, Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode Mode, float Yaw, float Pitch, float Dist, System.Numerics.Vector3 Focus, float Phase, float ActionT)[] shots = _animCaptureWeaponHandling
        ? [
            // 1. M16 Aiming (ADS side, front-left 3/4, front-right 3/4) + Low Ready & High Ready & Hipfire
            ("ads_side",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponAds,           -1.45f, 0.08f, 2.75f, new(0f, 1.24f, 0.16f), 0.00f, -1f),
            ("ads_front_l",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponAds,            0.78f, 0.08f, 2.70f, new(0f, 1.24f, 0.16f), 0.00f, -1f),
            ("ads_front_r",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponAds,           -0.68f, 0.08f, 2.70f, new(0f, 1.24f, 0.16f), 0.00f, -1f),
            ("low_ready",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponLowReady,      -0.85f, 0.10f, 2.95f, new(0f, 1.12f, 0.12f), 0.00f, -1f),
            ("high_ready",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponHighReady,     -1.05f, 0.10f, 2.85f, new(0f, 1.16f, 0.14f), 0.00f, -1f),
            ("hipfire",       Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponHipfire,       -1.05f, 0.10f, 2.95f, new(0f, 1.12f, 0.12f), 0.00f, -1f),
            // 2. Generic Carry & 2-Point Sling Wear Postures (Relaxed, Patrol Hang, Back Sling Front/Rear, American Shoulder)
            ("carry_relaxed", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponRelaxedCarry,  -0.65f, 0.10f, 2.95f, new(0f, 1.08f, 0.10f), 0.00f, -1f),
            ("patrol_front",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponPatrolSling,   -0.25f, 0.08f, 2.85f, new(0f, 1.12f, 0.06f), 0.00f, -1f),
            ("patrol_back_v", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponPatrolSling,    2.75f, 0.10f, 2.85f, new(0f, 1.14f, 0.00f), 0.00f, -1f),
            ("back_sling_b",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponBackSling,      2.90f, 0.08f, 2.85f, new(0f, 1.14f, -0.06f), 0.00f, -1f),
            ("back_sling_f",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponBackSling,     -0.20f, 0.08f, 2.85f, new(0f, 1.14f, 0.04f), 0.00f, -1f),
            ("shoulder_carry",Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponShoulderSling, -0.95f, 0.08f, 2.95f, new(0f, 1.14f, 0.00f), 0.00f, -1f),
            // 3. 2-Point Sling "Loop-Throw / Swim-Through" Donning Sequence (5 phases!)
            ("don_0_open",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponDonSling,       0.42f, 0.08f, 2.95f, new(0f, 1.16f, 0.10f), 0.18f, -1f),
            ("don_1_lift",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponDonSling,       0.42f, 0.08f, 2.95f, new(0f, 1.24f, 0.10f), 0.36f, -1f),
            ("don_2_swim",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponDonSling,       0.42f, 0.08f, 2.95f, new(0f, 1.26f, 0.10f), 0.50f, -1f),
            ("don_3_settle",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponDonSling,       0.32f, 0.08f, 2.90f, new(0f, 1.18f, 0.08f), 0.72f, -1f),
            ("don_4_cinch",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponDonSling,       0.20f, 0.08f, 2.85f, new(0f, 1.14f, 0.06f), 0.96f, -1f),
            // 4. Front-to-Back Sling Stow Transition (3 phases!)
            ("toback_0",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponSwimToBack,    -0.85f, 0.08f, 3.00f, new(0f, 1.18f, 0.05f), 0.25f, -1f),
            ("toback_1",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponSwimToBack,    -1.25f, 0.08f, 3.00f, new(0f, 1.22f, 0.02f), 0.55f, -1f),
            ("toback_2",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WeaponSwimToBack,     2.85f, 0.08f, 2.90f, new(0f, 1.16f, -0.04f), 0.95f, -1f),
          ]
        : _animCaptureCombat
        ? [
            // 0. Universal "Nameless" Default Stances + New High-Variety Showcase Moves
            ("nameless_sw",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordNamelessGuard,      -0.90f, 0.10f, 3.20f, new(0f, 1.02f, 0.08f), 0.00f, -1f),
            ("nameless_un",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.UnarmedNamelessGuard,    -0.85f, 0.10f, 2.95f, new(0f, 1.00f, 0.05f), 0.00f, -1f),
            ("west_zwerch",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestZwerchhau,      -0.75f, 0.10f, 3.30f, new(0f, 1.10f, 0.10f), 0.52f, -1f),
            ("west_mordhau",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestMordhau,        -0.85f, 0.10f, 3.30f, new(0f, 1.08f, 0.10f), 0.45f, -1f),
            ("east_kote",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordEastKoteUchi,       -1.15f, 0.10f, 3.30f, new(0f, 1.05f, 0.10f), 0.52f, -1f),
            ("spin_backkick", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.UnarmedSpinningBackKick, -1.25f, 0.10f, 3.15f, new(0f, 0.98f, 0.08f), 0.52f, -1f),
            ("seoi_nage",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ClinchSeoiNage,          -0.95f, 0.10f, 3.05f, new(0f, 0.85f, 0.05f), 0.50f, -1f),
            ("osoto_gari",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ClinchOsotoGari,         -1.25f, 0.10f, 3.10f, new(0f, 0.95f, 0.05f), 0.65f, -1f),
            ("double_leg",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ClinchDoubleLeg,         -1.25f, 0.10f, 3.05f, new(0f, 0.78f, 0.15f), 0.48f, -1f),
            // 1. Western HEMA Longsword Guards
            ("west_vomtag",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestVomTag,         -0.85f, 0.10f, 3.25f, new(0f, 1.05f, 0.05f), 0.00f, -1f),
            ("west_ochs",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestOchs,           -0.85f, 0.10f, 3.25f, new(0f, 1.05f, 0.05f), 0.00f, -1f),
            ("west_pflug",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestPflug,          -0.95f, 0.10f, 3.25f, new(0f, 1.00f, 0.10f), 0.00f, -1f),
            ("west_alber",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestAlber,          -0.95f, 0.10f, 3.25f, new(0f, 0.96f, 0.10f), 0.00f, -1f),
            ("west_halfsw",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestHalfSword,      -1.00f, 0.10f, 3.15f, new(0f, 0.98f, 0.12f), 0.00f, -1f),
            // 2. Western Zornhau Wrath Cut
            ("zorn_0",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestZornhau,        -0.75f, 0.10f, 3.35f, new(0f, 1.05f, 0.10f), 0.28f, -1f),
            ("zorn_1",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestZornhau,        -0.75f, 0.10f, 3.35f, new(0f, 1.05f, 0.10f), 0.48f, -1f),
            ("zorn_2",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestZornhau,        -0.75f, 0.10f, 3.35f, new(0f, 1.05f, 0.10f), 0.64f, -1f),
            ("zorn_3",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestZornhau,        -0.75f, 0.10f, 3.35f, new(0f, 1.05f, 0.10f), 0.85f, -1f),
            // 3. Eastern Kenjutsu / Kendo Guards + Shomen-Uchi
            ("east_chudan",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordEastChudan,         -0.88f, 0.10f, 3.25f, new(0f, 1.05f, 0.10f), 0.00f, -1f),
            ("east_jodan",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordEastJodan,          -0.88f, 0.10f, 3.35f, new(0f, 1.15f, 0.05f), 0.00f, -1f),
            ("east_hasso",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordEastHasso,          -0.70f, 0.10f, 3.30f, new(0f, 1.10f, 0.05f), 0.00f, -1f),
            ("shomen_0",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordEastShomenUchi,     -1.20f, 0.10f, 3.35f, new(0f, 1.10f, 0.10f), 0.30f, -1f),
            ("shomen_1",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordEastShomenUchi,     -1.20f, 0.10f, 3.35f, new(0f, 1.10f, 0.10f), 0.50f, -1f),
            ("shomen_2",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordEastShomenUchi,     -1.20f, 0.10f, 3.35f, new(0f, 1.10f, 0.10f), 0.66f, -1f),
            // 4. Western Cross-Draw & Stow + Iaido Nukitsuke & Noto (with live dynamic scabbard!)
            ("west_draw_0",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestDraw,           -0.75f, 0.10f, 3.20f, new(0f, 1.00f, 0.08f), 0.22f, -1f),
            ("west_draw_1",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestDraw,           -0.75f, 0.10f, 3.20f, new(0f, 1.00f, 0.08f), 0.55f, -1f),
            ("west_draw_2",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestDraw,           -0.75f, 0.10f, 3.20f, new(0f, 1.00f, 0.08f), 0.88f, -1f),
            ("west_stow_0",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestStow,           -0.75f, 0.10f, 3.20f, new(0f, 1.00f, 0.08f), 0.35f, -1f),
            ("west_stow_1",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordWestStow,           -0.75f, 0.10f, 3.20f, new(0f, 1.00f, 0.08f), 0.78f, -1f),
            ("iaido_draw_0",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordIaidoNukitsuke,      0.75f, 0.10f, 3.20f, new(0f, 0.96f, 0.06f), 0.24f, -1f),
            ("iaido_draw_1",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordIaidoNukitsuke,      0.75f, 0.10f, 3.20f, new(0f, 0.96f, 0.06f), 0.44f, -1f),
            ("iaido_draw_2",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordIaidoNukitsuke,      0.42f, 0.10f, 3.25f, new(0f, 0.98f, 0.08f), 0.80f, -1f),
            ("iaido_noto_0",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordIaidoNoto,           0.75f, 0.10f, 3.15f, new(0f, 0.96f, 0.05f), 0.42f, -1f),
            ("iaido_noto_1",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwordIaidoNoto,           0.75f, 0.10f, 3.15f, new(0f, 0.96f, 0.05f), 0.80f, -1f),
            // 5. Unarmed Striking (clean side-profile camera on Roundhouse Impact matching REF Muay Thai Roundhouse!)
            ("box_guard",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.UnarmedBoxingGuard,      -0.85f, 0.10f, 2.95f, new(0f, 1.00f, 0.05f), 0.00f, -1f),
            ("box_cross_0",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.UnarmedBoxingCross,      -1.20f, 0.10f, 3.05f, new(0f, 1.00f, 0.10f), 0.25f, -1f),
            ("box_cross_1",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.UnarmedBoxingCross,      -1.20f, 0.10f, 3.05f, new(0f, 1.00f, 0.10f), 0.56f, -1f),
            ("mt_kick_0",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.UnarmedMuayThaiRoundhouse,-1.25f, 0.10f, 3.20f, new(0f, 1.00f, 0.08f), 0.26f, -1f),
            ("mt_kick_1",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.UnarmedMuayThaiRoundhouse,-1.25f, 0.10f, 3.20f, new(0f, 1.00f, 0.08f), 0.52f, -1f),
            ("mt_teep",       Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.UnarmedMuayThaiTeep,     -1.35f, 0.10f, 3.10f, new(0f, 0.98f, 0.10f), 0.55f, -1f),
            // 6. Clinch & Grappling (with fixed non-crossing O-Goshi!)
            ("clinch_hook",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ClinchUnderhook,         -1.10f, 0.10f, 2.95f, new(0f, 0.92f, 0.10f), 0.50f, -1f),
            ("clinch_knee",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ClinchThaiKnee,          -1.25f, 0.10f, 3.00f, new(0f, 0.96f, 0.10f), 0.54f, -1f),
            ("ogoshi_0",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ClinchHipThrowOGoshi,    -0.85f, 0.10f, 3.05f, new(0f, 0.92f, 0.05f), 0.22f, -1f),
            ("ogoshi_1",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ClinchHipThrowOGoshi,    -0.85f, 0.10f, 3.05f, new(0f, 0.88f, 0.05f), 0.50f, -1f),
            ("ogoshi_2",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ClinchHipThrowOGoshi,    -0.85f, 0.10f, 3.05f, new(0f, 0.92f, 0.05f), 0.78f, -1f),
            ("footsweep",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ClinchFootSweep,         -0.75f, 0.10f, 3.05f, new(0f, 0.92f, 0.08f), 0.55f, -1f),
          ]
        : _animCaptureAir
        ? [
            // 1. Front Flip (6 phases matching ref_somersault.jpg — Set -> Pitch-In -> Tight Ball Tuck -> Late Tuck -> Open-Out -> Land Prep; facing RIGHT)
            ("fflip_0",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirFrontFlip,      -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.06f, -1f),
            ("fflip_1",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirFrontFlip,      -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.22f, -1f),
            ("fflip_2",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirFrontFlip,      -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.42f, -1f),
            ("fflip_3",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirFrontFlip,      -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.62f, -1f),
            ("fflip_4",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirFrontFlip,      -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.80f, -1f),
            ("fflip_5",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirFrontFlip,      -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.95f, -1f),
            // 2. Back Flip (6 phases — Tall Arched Set -> Back Tuck -> Inverted -> Open-Out -> Land Prep; facing RIGHT)
            ("bflip_0",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirBackFlip,       -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.06f, -1f),
            ("bflip_1",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirBackFlip,       -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.22f, -1f),
            ("bflip_2",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirBackFlip,       -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.42f, -1f),
            ("bflip_3",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirBackFlip,       -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.62f, -1f),
            ("bflip_4",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirBackFlip,       -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.80f, -1f),
            ("bflip_5",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirBackFlip,       -1.57f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.95f, -1f),
            // 3. Side Flip (6 phases viewed from Front — rolls cleanly sideways left!)
            ("sflip_0",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirSideFlip,        0.00f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.06f, -1f),
            ("sflip_1",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirSideFlip,        0.00f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.22f, -1f),
            ("sflip_2",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirSideFlip,        0.00f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.42f, -1f),
            ("sflip_3",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirSideFlip,        0.00f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.62f, -1f),
            ("sflip_4",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirSideFlip,        0.00f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.80f, -1f),
            ("sflip_5",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirSideFlip,        0.00f, 0.08f, 3.25f, new(0f, 0.96f, 0f), 0.95f, -1f),
            // 4. Zero-G NASA-STD-3001 Neutral Body Posture (Side, Front, Top matching the 3 orthographic NASA diagrams in ref_nbp.png!)
            ("nbp_side",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ZeroGFloat,        -1.57f, 0.06f, 3.05f, new(0f, 0.98f, 0.08f), 0.00f, -1f),
            ("nbp_front", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ZeroGFloat,         0.00f, 0.06f, 3.05f, new(0f, 0.98f, 0.00f), 0.00f, -1f),
            ("nbp_top",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.ZeroGFloat,        -1.57f, 1.44f, 3.05f, new(0f, 0.98f, 0.12f), 0.00f, -1f),
            // 5. High-Speed Freefall Belly-Arch (Side & 3/4) + Ground-Proximity Pre-Impact Spot & Brace
            ("ff_arch_s", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirFreefallArch,   -1.57f, 0.10f, 3.25f, new(0f, 0.96f, 0f), 0.00f, -1f),
            ("ff_arch_q", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirFreefallArch,   -0.65f, 0.45f, 3.25f, new(0f, 0.96f, 0f), 0.00f, -1f),
            ("ff_brace",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.AirPreImpactBrace, -1.35f, 0.10f, 3.15f, new(0f, 0.96f, 0f), 0.00f, -1f),
            // 6. Zero-Keyframe Fall Recovery (Tumbling Flail, Head/Face Shield, Forward & Backward Ukemi Breakfall)
            ("rec_flail", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.FallFlail,          0.45f, 0.12f, 3.15f, new(0f, 0.96f, 0f), 0.25f, -1f),
            ("rec_shield",Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.FallHeadShield,     0.45f, 0.12f, 2.95f, new(0f, 0.98f, 0f), 0.00f, -1f),
            ("rec_uk_fwd",Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.FallUkemiBrace,    -1.25f, 0.10f, 3.05f, new(0f, 0.96f, 0f), 0.20f, -1f),
            ("rec_uk_bck",Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.FallUkemiBrace,    -1.25f, 0.10f, 3.05f, new(0f, 0.96f, 0f), 0.80f, -1f),
          ]
        : _animCaptureSwim
        ? [
            // 1. Breaststroke Side View (6 phases matching strip_breaststroke2.png — swimmer facing LEFT)
            ("breast_side_0",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 0.06f, 3.25f, new(0f, 0.92f, 0.00f), 0.05f, -1f),
            ("breast_side_1",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 0.06f, 3.25f, new(0f, 0.92f, 0.00f), 0.20f, -1f),
            ("breast_side_2",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 0.06f, 3.25f, new(0f, 0.92f, 0.00f), 0.35f, -1f),
            ("breast_side_3",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 0.06f, 3.25f, new(0f, 0.92f, 0.00f), 0.52f, -1f),
            ("breast_side_4",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 0.06f, 3.25f, new(0f, 0.92f, 0.00f), 0.68f, -1f),
            ("breast_side_5",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 0.06f, 3.25f, new(0f, 0.92f, 0.00f), 0.83f, -1f),
            // 2. Breaststroke Top View (6 phases matching strip_breaststroke3.png — head to LEFT, feet to RIGHT)
            ("breast_top_0",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 1.44f, 3.45f, new(0f, 0.92f, 0.00f), 0.05f, -1f),
            ("breast_top_1",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 1.44f, 3.45f, new(0f, 0.92f, 0.00f), 0.20f, -1f),
            ("breast_top_2",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 1.44f, 3.45f, new(0f, 0.92f, 0.00f), 0.35f, -1f),
            ("breast_top_3",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 1.44f, 3.45f, new(0f, 0.92f, 0.00f), 0.52f, -1f),
            ("breast_top_4",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 1.44f, 3.45f, new(0f, 0.92f, 0.00f), 0.68f, -1f),
            ("breast_top_5",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 1.57f, 1.44f, 3.45f, new(0f, 0.92f, 0.00f), 0.83f, -1f),
            // 3. Breaststroke Front View (6 phases matching strip_breaststroke.png)
            ("breast_front_0", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 0.00f, 0.08f, 2.95f, new(0f, 0.95f, 0.30f), 0.05f, -1f),
            ("breast_front_1", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 0.00f, 0.08f, 2.95f, new(0f, 0.95f, 0.30f), 0.20f, -1f),
            ("breast_front_2", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 0.00f, 0.08f, 2.95f, new(0f, 0.95f, 0.30f), 0.35f, -1f),
            ("breast_front_3", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 0.00f, 0.08f, 2.95f, new(0f, 0.95f, 0.30f), 0.52f, -1f),
            ("breast_front_4", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 0.00f, 0.08f, 2.95f, new(0f, 0.95f, 0.30f), 0.68f, -1f),
            ("breast_front_5", Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimBreaststroke, 0.00f, 0.08f, 2.95f, new(0f, 0.95f, 0.30f), 0.83f, -1f),
            // 4. Sidestroke Side View (6 phases matching ref_sidestroke.png — lying on right side, chest facing camera, head LEFT)
            ("side_0",         Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimSidestroke,   1.57f, 0.08f, 3.25f, new(0f, 0.92f, 0.00f), 0.05f, -1f),
            ("side_1",         Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimSidestroke,   1.57f, 0.08f, 3.25f, new(0f, 0.92f, 0.00f), 0.20f, -1f),
            ("side_2",         Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimSidestroke,   1.57f, 0.08f, 3.25f, new(0f, 0.92f, 0.00f), 0.36f, -1f),
            ("side_3",         Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimSidestroke,   1.57f, 0.08f, 3.25f, new(0f, 0.92f, 0.00f), 0.54f, -1f),
            ("side_4",         Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimSidestroke,   1.57f, 0.08f, 3.25f, new(0f, 0.92f, 0.00f), 0.72f, -1f),
            ("side_5",         Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimSidestroke,   1.57f, 0.08f, 3.25f, new(0f, 0.92f, 0.00f), 0.92f, -1f),
            // 5. Treading Water / Eggbeater + Hand Sculling (4 phases Front-3/4 view)
            ("tread_0",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimTread,        0.42f, 0.12f, 3.15f, new(0f, 0.92f, 0.00f), 0.00f, -1f),
            ("tread_1",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimTread,        0.42f, 0.12f, 3.15f, new(0f, 0.92f, 0.00f), 0.25f, -1f),
            ("tread_2",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimTread,        0.42f, 0.12f, 3.15f, new(0f, 0.92f, 0.00f), 0.50f, -1f),
            ("tread_3",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimTread,        0.42f, 0.12f, 3.15f, new(0f, 0.92f, 0.00f), 0.75f, -1f),
            // 6. Underwater Streamline Dive Breaststroke (4 phases Side view — pitched down 28 deg, zero breath lift)
            ("dive_0",         Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimUnderwater,   1.57f, 0.06f, 3.35f, new(0f, 0.92f, 0.00f), 0.05f, -1f),
            ("dive_1",         Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimUnderwater,   1.57f, 0.06f, 3.35f, new(0f, 0.92f, 0.00f), 0.35f, -1f),
            ("dive_2",         Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimUnderwater,   1.57f, 0.06f, 3.35f, new(0f, 0.92f, 0.00f), 0.68f, -1f),
            ("dive_3",         Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.SwimUnderwater,   1.57f, 0.06f, 3.35f, new(0f, 0.92f, 0.00f), 0.83f, -1f),
          ]
        : _animCaptureCycles
        ? [
            // 1. Walk (4 phases across full cycle matching walk_full.gif)
            ("walk_0",       Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Walk,         -1.50f, 0.10f, 3.30f, new(0f, 0.96f, 0f),  0.00f, -1f),
            ("walk_1",       Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Walk,         -1.50f, 0.10f, 3.30f, new(0f, 0.96f, 0f),  0.25f, -1f),
            ("walk_2",       Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Walk,         -1.50f, 0.10f, 3.30f, new(0f, 0.96f, 0f),  0.50f, -1f),
            ("walk_3",       Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Walk,         -1.50f, 0.10f, 3.30f, new(0f, 0.96f, 0f),  0.75f, -1f),
            // 2. Jog (4 phases matching idle_jog.gif F55..F86)
            ("jog_0",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Jog,          -1.50f, 0.10f, 3.30f, new(0f, 0.94f, 0f),  0.04f, -1f),
            ("jog_1",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Jog,          -1.50f, 0.10f, 3.30f, new(0f, 0.94f, 0f),  0.28f, -1f),
            ("jog_2",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Jog,          -1.50f, 0.10f, 3.30f, new(0f, 0.94f, 0f),  0.54f, -1f),
            ("jog_3",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Jog,          -1.50f, 0.10f, 3.30f, new(0f, 0.94f, 0f),  0.78f, -1f),
            // 3. Run / Sprint (4 phases matching ref.gif F0..F22)
            ("sprint_0",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Run,          -1.50f, 0.10f, 3.35f, new(0f, 0.94f, 0f),  0.04f, -1f),
            ("sprint_1",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Run,          -1.50f, 0.10f, 3.35f, new(0f, 0.94f, 0f),  0.28f, -1f),
            ("sprint_2",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Run,          -1.50f, 0.10f, 3.35f, new(0f, 0.94f, 0f),  0.54f, -1f),
            ("sprint_3",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Run,          -1.50f, 0.10f, 3.35f, new(0f, 0.94f, 0f),  0.78f, -1f),
            // 4. Walk Crouch (4 phases — ultra-low stealth creep)
            ("wcrouch_0",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.CrouchWalk,   -1.50f, 0.10f, 2.75f, new(0f, 0.58f, 0.08f), 0.00f, -1f),
            ("wcrouch_1",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.CrouchWalk,   -1.50f, 0.10f, 2.75f, new(0f, 0.58f, 0.08f), 0.25f, -1f),
            ("wcrouch_2",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.CrouchWalk,   -1.50f, 0.10f, 2.75f, new(0f, 0.58f, 0.08f), 0.50f, -1f),
            ("wcrouch_3",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.CrouchWalk,   -1.50f, 0.10f, 2.75f, new(0f, 0.58f, 0.08f), 0.75f, -1f),
            // 5. Jog Crouch / Crouch-Run (4 phases matching crouch.gif F24..F62)
            ("jcrouch_0",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.CrouchRun,    -1.50f, 0.10f, 2.85f, new(0f, 0.64f, 0.08f), 0.04f, -1f),
            ("jcrouch_1",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.CrouchRun,    -1.50f, 0.10f, 2.85f, new(0f, 0.64f, 0.08f), 0.28f, -1f),
            ("jcrouch_2",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.CrouchRun,    -1.50f, 0.10f, 2.85f, new(0f, 0.64f, 0.08f), 0.54f, -1f),
            ("jcrouch_3",    Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.CrouchRun,    -1.50f, 0.10f, 2.85f, new(0f, 0.64f, 0.08f), 0.78f, -1f),
            // 6. Walk Crawl (4 phases — ultra-low belly-hugging stealth creep)
            ("wcrawl_0",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WalkCrawl,     1.54f, 0.14f, 2.70f, new(0f, 0.20f, -0.05f), 0.02f, -1f),
            ("wcrawl_1",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WalkCrawl,     1.54f, 0.14f, 2.70f, new(0f, 0.20f, -0.05f), 0.27f, -1f),
            ("wcrawl_2",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WalkCrawl,     1.54f, 0.14f, 2.70f, new(0f, 0.20f, -0.05f), 0.52f, -1f),
            ("wcrawl_3",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.WalkCrawl,     1.54f, 0.14f, 2.70f, new(0f, 0.20f, -0.05f), 0.77f, -1f),
            // 7. Fast Crawl (4 phases — lifted tabletop MGSV ladder crawl)
            ("crawl_0",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.FrontCrawl,    1.54f, 0.14f, 2.70f, new(0f, 0.24f, -0.05f), 0.02f, -1f),
            ("crawl_1",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.FrontCrawl,    1.54f, 0.14f, 2.70f, new(0f, 0.24f, -0.05f), 0.27f, -1f),
            ("crawl_2",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.FrontCrawl,    1.54f, 0.14f, 2.70f, new(0f, 0.24f, -0.05f), 0.52f, -1f),
            ("crawl_3",      Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.FrontCrawl,    1.54f, 0.14f, 2.70f, new(0f, 0.24f, -0.05f), 0.77f, -1f),
            // 8. Wall Mantle (4 phases: Pull -> Hook -> Step-Over -> Top-Out matching mantle.gif)
            ("mantle_0",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.LedgeClamber,  2.92f, 0.16f, 3.10f, new(0f, 0.88f, 0.10f), -1f, 1.15f * 0.26f),
            ("mantle_1",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.LedgeClamber,  2.92f, 0.16f, 3.10f, new(0f, 0.88f, 0.10f), -1f, 1.15f * 0.46f),
            ("mantle_2",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.LedgeClamber,  2.92f, 0.16f, 3.10f, new(0f, 0.88f, 0.10f), -1f, 1.15f * 0.74f),
            ("mantle_3",     Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.LedgeClamber,  2.92f, 0.16f, 3.10f, new(0f, 0.88f, 0.10f), -1f, 1.15f * 0.94f),
          ]
        : [
            ("01_idle",          Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Idle,         -1.15f, 0.12f, 3.35f, new(0f, 1.00f, 0f),  -1f,   -1f),
            ("02_walk",          Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Walk,         -1.50f, 0.10f, 3.35f, new(0f, 0.98f, 0f),  0.04f, -1f),
            ("03_jog",           Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Jog,          -1.50f, 0.10f, 3.35f, new(0f, 0.96f, 0f),  0.06f, -1f),
            ("04_sprint",        Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Run,          -1.50f, 0.10f, 3.35f, new(0f, 0.94f, 0f),  0.28f, -1f),
            ("05_crouch_idle",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Crouch,       -1.54f, 0.10f, 2.55f, new(0f, 0.54f, 0.06f), -1f, -1f),
            ("06_crouch_walk",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.CrouchRun,    -1.50f, 0.10f, 2.75f, new(0f, 0.62f, 0.08f), 0.05f, -1f),
            ("07_prone_crawl",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.FrontCrawl,    1.54f, 0.12f, 2.70f, new(0f, 0.24f, -0.05f), 0.52f, -1f),
            ("08_brake_pivot",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.Pivot180,     -0.35f, 0.28f, 2.95f, new(0f, 0.66f, 0f),  -1f,   0.65f + 0.42f * 0.30f),
            ("09_dolphin_dive",  Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.DolphinDive,  -1.45f, 0.14f, 3.35f, new(0f, 0.50f, 0.25f), -1f, 0.65f + 0.56f * 0.34f),
            ("10_mantle_hook",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.LedgeClamber,  2.92f, 0.16f, 3.10f, new(0f, 0.88f, 0.10f), -1f, 1.15f * 0.46f),
            ("11_mantle_step",   Asswipe.Client.Systems.Editor.ProceduralEditorSystem.PreviewMode.LedgeClamber,  2.92f, 0.16f, 3.10f, new(0f, 0.88f, 0.10f), -1f, 1.15f * 0.74f),
          ];

        if (_animCaptureStep >= shots.Length)
        {
            _animCaptureDir = null;
            RequestClose();
            return;
        }

        var s = shots[_animCaptureStep];
        if (_animCaptureWaitFrames == waitPerShot)
        {
            editor.SetCapturePose(s.Mode, s.Yaw, s.Pitch, s.Dist, s.Focus, s.Phase, s.ActionT, hideUi: true);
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
            if (_animCaptureStep >= shots.Length)
            {
                _animCaptureDir = null;
                RequestClose();
            }
        }
    }

    protected virtual void OnStartup() { }
    protected virtual void OnUpdate(float deltaTime) { }
    protected virtual void OnShutdown() { }
    public void Dispose() => RequestClose();
}
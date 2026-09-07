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
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

namespace Asswipe.Engine;

public abstract class EngineApp : EngineClass, IDisposable
{
    protected IWindow Window { get; }
    protected VulkanContext Vulkan { get; private set; } = null!;
    protected WindowTarget PrimaryTarget { get; private set; } = null!;
    protected VulkanMeshManager MeshManager { get; private set; } = null!;
    protected VulkanMaterialManager MaterialManager { get; private set; } = null!;
    protected VulkanTextureManager TextureManager { get; private set; } = null!;
    protected VulkanBufferManager BufferManager { get; private set; } = null!;
    protected SceneRayTracingManager SceneRayTracingManager { get; private set; } = null!;

    // Render Pass
    protected DeferredRenderPass DeferredPass { get; private set; } = null!;
    protected ShadowRenderPass ShadowPass { get; private set; } = null!;

    // Pipelines
    protected VulkanPipelineBuilder GBufferPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder TextPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder ShadowPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder DeferredLightingPipelineBuilder { get; private set; } = null!;
    protected VulkanSplashFontRenderer SplashFontRenderer { get; private set; } = null!;
    protected VulkanPipelineBuilder SplashPipelineBuilder { get; private set; } = null!;

    // Descriptor Layouts
    protected DescriptorSetLayout DeferredSet0Layout { get; private set; }
    protected DescriptorSetLayout GBufferMaterialSet0Layout { get; private set; }
    protected DescriptorSetLayout GBufferSkinningSet1Layout { get; private set; }
    protected DescriptorSetLayout ShadowSet1Layout { get; private set; }
    protected DescriptorSetLayout SplashDescriptorSetLayout { get; private set; }
    protected DescriptorSet SplashDescriptorSet { get; private set; }

    protected PhysicsContext PhysicsContext { get; private set; }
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

    private unsafe void InternalLoad()
    {
        Vulkan = new VulkanContext(Window.Title, Window);
        PrimaryTarget = Vulkan.Targets[0];

        InputContext = Window.CreateInput();
        Input.RegisterWindow(InputContext);

        BufferManager = new VulkanBufferManager(
            Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice, Vulkan.CommandPool, Vulkan.GraphicsQueue
        );

        InitSplashSystem();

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
        MaterialManager = new VulkanMaterialManager(Vulkan, TextureManager, GBufferMaterialSet0Layout);

        // --- DISPLAY LOADING STEP 3 ---
        DrawSplashText("Loading Engine Prototypes & Compiling Shaders...", 0.7f);

        Core = new Core(Vulkan.Vk, MeshManager, TextureManager, MaterialManager, "Assets/Prototypes");
        PhysicsContext = new PhysicsContext();

        CompilePipelines();

        PrimaryTarget.Swapchain.OnSwapchainResized += OnSwapchainResized;
        Window.FramebufferResize += OnFramebufferResize;

        OnSwapchainResized(PrimaryTarget.Swapchain.Extent);

        // --- DISPLAY FINAL STEP ---
        DrawSplashText("Starting Engine...", 1.0f);

        OnStartup();
    }

    private void CompilePipelines()
    {
        using var compiler = new RuntimeShaderCompiler();
        byte[] gbufferVert = compiler.LoadShaderFromFile("Assets/Shaders/gbuffer.vert", ShaderKind.VertexShader);
        byte[] gbufferFrag = compiler.LoadShaderFromFile("Assets/Shaders/gbuffer.frag", ShaderKind.FragmentShader);
        byte[] textVert = compiler.LoadShaderFromFile("Assets/Shaders/text.vert", ShaderKind.VertexShader);
        byte[] textFrag = compiler.LoadShaderFromFile("Assets/Shaders/text.frag", ShaderKind.FragmentShader);
        byte[] deferredVert = compiler.LoadShaderFromFile("Assets/Shaders/deferred_lighting.vert", ShaderKind.VertexShader);
        byte[] deferredFrag = compiler.LoadShaderFromFile("Assets/Shaders/deferred_lighting.frag", ShaderKind.FragmentShader);
        byte[] shadowVert = compiler.LoadShaderFromFile("Assets/Shaders/shadow.vert", ShaderKind.VertexShader);

        Format colorFormat = PrimaryTarget.Swapchain.ImageFormat;
        Format depthFormat = Vulkan.FindDepthFormat();
        Format[] gBufferFormats = { Format.R8G8B8A8Unorm, Format.R8G8B8A8Unorm, Format.R8G8B8A8Unorm };

        GBufferPipelineBuilder = FoxPipelineFactory.CreateGBufferPipeline(
            Vulkan.Vk, Vulkan.Device, gbufferVert, gbufferFrag, depthFormat, gBufferFormats,
            new[] { GBufferMaterialSet0Layout, GBufferSkinningSet1Layout }
        );

        TextPipelineBuilder = FoxPipelineFactory.Create3DTextPipeline(
            Vulkan.Vk, Vulkan.Device, textVert, textFrag, depthFormat, gBufferFormats,
            new[] { GBufferMaterialSet0Layout }
        );

        DeferredLightingPipelineBuilder = FoxPipelineFactory.CreateDeferredLightingPipeline(
            Vulkan.Vk, Vulkan.Device, deferredVert, deferredFrag, colorFormat,
            new[] { DeferredSet0Layout, ShadowSet1Layout }
        );
    }

    private unsafe void InternalRender(double deltaTime)
    {
        if (Window.FramebufferSize.X == 0 || Window.FramebufferSize.Y == 0) return;

        var swapchain = PrimaryTarget.Swapchain;
        if (!swapchain.BeginFrame(out CommandBuffer cmd)) return;

        MeshManager.Tick();
        Viewport viewport = new() { Width = swapchain.Extent.Width, Height = swapchain.Extent.Height, MinDepth = 0.0f, MaxDepth = 1.0f };
        Vulkan.Vk.CmdSetViewport(cmd, 0, 1, &viewport);

        Rect2D scissor = new() { Extent = swapchain.Extent };
        Vulkan.Vk.CmdSetScissor(cmd, 0, 1, &scissor);


        // 2. Update Descriptor Set with current TLAS
        ShadowPass.UpdateDescriptorSet(SceneRayTracingManager.Tlas, swapchain.CurrentFrame);

        // 3. Execute Render Passes
        ExecuteGBufferPass(cmd, (float)deltaTime);
        // 1. Build or Update TLAS for current frame
        SceneRayTracingManager.BuildAccelerationStructure(cmd, Core.World, BufferManager, Vulkan);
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
        Core.World.Set(new RenderFrameContextComponent
        {
            CommandBuffer = cmd,
            MeshPipeline = GBufferPipelineBuilder.Pipeline,
            MeshPipelineLayout = GBufferPipelineBuilder.PipelineLayout,
            TextPipeline = TextPipelineBuilder.Pipeline,
            TextPipelineLayout = TextPipelineBuilder.PipelineLayout,
            ViewportHeight = (int)PrimaryTarget.Swapchain.Extent.Height,
            ViewportWidth = (int)PrimaryTarget.Swapchain.Extent.Width,
            LightBufferContext = new LightBufferContext
            {
                HostProbesPtr = BufferManager.HostProbesPtr,
                HostLightsPtr = BufferManager.HostLightsPtr,
                MaxProbes = BufferManager.MaxProbes,
                MaxLights = BufferManager.MaxLights,
                ActiveProbeCount = 0,
                ActiveLightCount = 0
            },
            DeferredLightingPushConstants = new()
        });
        Core.World.Set(new PhysicsContextComponent
        {
            PhysicsContext = PhysicsContext,
        });

        Core.TickRender(deltaTime);
        ref var frameCtx = ref Core.World.GetMut<RenderFrameContextComponent>();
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
        Vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, TextPipelineBuilder.Pipeline);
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
        Vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, DeferredLightingPipelineBuilder.Pipeline);

        DescriptorSet* sets = stackalloc DescriptorSet[2];
        sets[0] = DeferredPass.DescriptorSet;
        sets[1] = ShadowPass.ShadowDescriptorSets[swapchain.CurrentFrame];

        Vulkan.Vk.CmdBindDescriptorSets(
            cmd,
            PipelineBindPoint.Graphics,
            DeferredLightingPipelineBuilder.PipelineLayout,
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
                DeferredLightingPipelineBuilder.PipelineLayout,
                ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                0,
                (uint)sizeof(DeferredLightingPushConstants),
                pushData
            );
        }

        Vulkan.Vk.CmdDraw(cmd, 3, 1, 0, 0);
        Vulkan.Vk.CmdEndRendering(cmd);
    }

    public unsafe void DrawSplashText(string message, float progressPercent = 0.0f)
    {
        var swapchain = PrimaryTarget.Swapchain;
        if (!swapchain.BeginFrame(out CommandBuffer cmd)) return;

        // Set Viewport & Scissor to Swapchain Extent
        Viewport viewport = new() { Width = swapchain.Extent.Width, Height = swapchain.Extent.Height, MinDepth = 0.0f, MaxDepth = 1.0f };
        Vulkan.Vk.CmdSetViewport(cmd, 0, 1, &viewport);

        Rect2D scissor = new() { Extent = swapchain.Extent };
        Vulkan.Vk.CmdSetScissor(cmd, 0, 1, &scissor);

        // 1. Transition swapchain image for color attachment write
        VulkanBarrierHelper.TransitionImageLayout(
            Vulkan.Vk, cmd,
            swapchain.SwapchainImages[swapchain.ImageIndex],
            ImageLayout.Undefined,
            ImageLayout.ColorAttachmentOptimal
        );

        // 2. Begin rendering directly to Swapchain (No G-Buffer involved)
        RenderingAttachmentInfo colorAttachment = new()
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = swapchain.SwapchainImageViews[swapchain.ImageIndex],
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { Color = new ClearColorValue(0.05f, 0.05f, 0.08f, 1.0f) } // Dark slate background
        };

        RenderingInfo passInfo = new()
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D { Extent = swapchain.Extent },
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorAttachment
        };

        Vulkan.Vk.CmdBeginRendering(cmd, &passInfo);

        // 3. Render dynamic text geometry here using your font renderer/vertex buffer
        // Example: RenderTextBuffer(cmd, message);

        Vulkan.Vk.CmdEndRendering(cmd);

        // 4. Transition image for presentation and submit frame
        VulkanBarrierHelper.TransitionImageLayout(
            Vulkan.Vk, cmd,
            swapchain.SwapchainImages[swapchain.ImageIndex],
            ImageLayout.ColorAttachmentOptimal,
            ImageLayout.PresentSrcKhr
        );

        swapchain.EndFrame(cmd);
    }

    private unsafe void InitSplashSystem()
    {
        // 1. Initialize Font Atlas Engine
        SplashFontRenderer = new VulkanSplashFontRenderer(
            Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice, BufferManager, "Assets/Fonts/Consolas.ttf", 28.0f
        );

        // 2. Create Descriptor Layout (Binding 0: Combined Image Sampler)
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

        Vulkan.Vk.CreateDescriptorSetLayout(Vulkan.Device, &layoutInfo, null, out var setLayout);
        SplashDescriptorSetLayout = setLayout;

        // 3. Allocate and Write Descriptor Set
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = Vulkan.DescriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &setLayout
        };

        fixed (DescriptorSet* setPtr = &SplashDescriptorSet)
        {
            Vulkan.Vk.AllocateDescriptorSets(Vulkan.Device, &allocInfo, SplashDescriptorSet);
        }

        DescriptorImageInfo imageInfo = new()
        {
            Sampler = SplashFontRenderer.FontSampler,
            ImageView = SplashFontRenderer.FontImageView,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = SplashDescriptorSet,
            DstBinding = 0,
            DstArrayElement = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfo
        };

        Vulkan.Vk.UpdateDescriptorSets(Vulkan.Device, 1, &write, 0, null);

        // 4. Compile Splash Pipeline
        using var compiler = new RuntimeShaderCompiler();
        byte[] vertShader = compiler.LoadShaderFromFile("Assets/Shaders/splash_text.vert", ShaderKind.VertexShader);
        byte[] fragShader = compiler.LoadShaderFromFile("Assets/Shaders/splash_text.frag", ShaderKind.FragmentShader);

        SplashPipelineBuilder = FoxPipelineFactory.CreateSplashTextPipeline(
            Vulkan.Vk, Vulkan.Device, vertShader, fragShader, PrimaryTarget.Swapchain.ImageFormat,
            new[] { SplashDescriptorSetLayout }
        );
    }

    private RenderingAttachmentInfo CreateAttachmentInfo(ImageView view, ImageLayout layout, ClearValue clear)
        => new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = clear };

    private RenderingAttachmentInfo CreateAttachmentInfo(ImageView view, ImageLayout layout, AttachmentLoadOp loadOp)
        => new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = loadOp, StoreOp = AttachmentStoreOp.Store };

    private void OnSwapchainResized(Extent2D extent) => DeferredPass.ResizeTargets(extent, Vulkan.FindDepthFormat(), BufferManager.ProbeBuffer, BufferManager.LightBuffer, BufferManager.LightBufferSize, BufferManager.CountsBuffer, BufferManager.CountsBufferSize);

    private void OnFramebufferResize(Vector2D<int> size) => PrimaryTarget.Swapchain.IsSizeDirty = true;
    private void InternalUpdate(double deltaTime)
    {
        float dt = (float)deltaTime;

        Core.World.Set(new PhysicsContextComponent { PhysicsContext = PhysicsContext });
        Core.TickUpdate(dt);

        OnUpdate(dt);
        Input.Update();
    }

    private unsafe void InternalClosing()
    {
        Vulkan.Vk.DeviceWaitIdle(Vulkan.Device);
        OnShutdown();

        DeferredPass.Dispose();
        ShadowPass.Dispose();

        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, DeferredSet0Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, GBufferMaterialSet0Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, ShadowSet1Layout, null);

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
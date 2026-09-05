using System;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Passes;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Asswipe.Engine.Physics;
using Asswipe.Engine.Pipelines;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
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

    // Ray Tracing / TLAS
    protected KhrAccelerationStructure KhrAccel { get; private set; } = null!;
    protected VulkanTLAS Tlas { get; private set; } = null!;

    // Render Pass
    protected DeferredRenderPass DeferredPass { get; private set; } = null!;
    protected ShadowRenderPass ShadowPass { get; private set; } = null!;

    // Pipelines
    protected VulkanPipelineBuilder GBufferPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder TextPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder ShadowPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder DeferredLightingPipelineBuilder { get; private set; } = null!;

    // Descriptor Layouts
    protected DescriptorSetLayout DeferredSet0Layout { get; private set; }
    protected DescriptorSetLayout GBufferMaterialSet0Layout { get; private set; }
    protected DescriptorSetLayout ShadowSet1Layout { get; private set; }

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

        // Fix Line 74: Pass CommandPool and GraphicsQueue to VulkanBufferManager
        BufferManager = new VulkanBufferManager(
            Vulkan.Vk,
            Vulkan.Device,
            Vulkan.PhysicalDevice,
            Vulkan.CommandPool,
            Vulkan.GraphicsQueue
        );

        // Initialize Acceleration Structure Extension
        if (!Vulkan.Vk.TryGetDeviceExtension(Vulkan.Instance, Vulkan.Device, out KhrAccelerationStructure khrAccel))
        {
            throw new Exception("[EngineApp] VK_KHR_acceleration_structure extension is not supported or enabled.");
        }
        KhrAccel = khrAccel;

        Tlas = new VulkanTLAS(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice, KhrAccel);

        DeferredSet0Layout = FoxPipelineFactory.CreateDeferredLightingDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        GBufferMaterialSet0Layout = FoxPipelineFactory.CreateGBufferMaterialDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        ShadowSet1Layout = FoxPipelineFactory.CreateShadowMapDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);

        DeferredPass = new DeferredRenderPass(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice);
        DeferredPass.InitializeDescriptors(DeferredSet0Layout);

        ShadowPass = new ShadowRenderPass(Vulkan.Vk, Vulkan.Device, Vulkan.DescriptorPool);
        ShadowPass.InitializeDescriptors(ShadowSet1Layout, PrimaryTarget.Swapchain.MaxFramesInFlight);

        MeshManager = new VulkanMeshManager(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice, KhrAccel, BufferManager);
        TextureManager = new VulkanTextureManager(Vulkan);
        MaterialManager = new VulkanMaterialManager(Vulkan, TextureManager, GBufferMaterialSet0Layout);
        Core = new Core(Vulkan.Vk, MeshManager, TextureManager, MaterialManager, "Assets/Prototypes");
        PhysicsContext = new PhysicsContext();

        CompilePipelines();

        PrimaryTarget.Swapchain.OnSwapchainResized += OnSwapchainResized;
        Window.FramebufferResize += OnFramebufferResize;

        OnSwapchainResized(PrimaryTarget.Swapchain.Extent);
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
            new[] { GBufferMaterialSet0Layout }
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

        Viewport viewport = new() { Width = swapchain.Extent.Width, Height = swapchain.Extent.Height, MinDepth = 0.0f, MaxDepth = 1.0f };
        Vulkan.Vk.CmdSetViewport(cmd, 0, 1, &viewport);

        Rect2D scissor = new() { Extent = swapchain.Extent };
        Vulkan.Vk.CmdSetScissor(cmd, 0, 1, &scissor);

        // 1. Build or Update TLAS for current frame
        BuildAccelerationStructure(cmd);

        // 2. Update Descriptor Set with current TLAS
        ShadowPass.UpdateDescriptorSet(Tlas, swapchain.CurrentFrame);

        // 3. Execute Render Passes
        ExecuteGBufferPass(cmd, (float)deltaTime);
        ExecuteTextPass(cmd, (float)deltaTime);
        ExecuteDeferredLightingPass(cmd);

        VulkanBarrierHelper.TransitionImageLayout(Vulkan.Vk, cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr);
        swapchain.EndFrame(cmd);
    }

    private unsafe void BuildAccelerationStructure(CommandBuffer cmd)
    {
        Span<AccelerationStructureInstanceKHR> instances = GetSceneInstances();
        if (instances.IsEmpty) return;

        // 1. Upload instances and trigger TLAS build commands into the command buffer
        Tlas.Build(cmd, instances, BufferManager);

        // 2. Insert execution barrier to guarantee TLAS construction finishes before ray queries run
        MemoryBarrier barrier = new()
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr,
            DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr
        };

        Vulkan.Vk.CmdPipelineBarrier(
            cmd,
            PipelineStageFlags.AccelerationStructureBuildBitKhr,
            PipelineStageFlags.FragmentShaderBit,
            0,
            1, &barrier,
            0, null,
            0, null
        );
    }

    protected unsafe AccelerationStructureInstanceKHR[] GetSceneInstances()
    {
        var meshManager = Core.World.Get<EngineContext>().MeshManager;
        var instances = new List<AccelerationStructureInstanceKHR>();

        Core.World.Query<TransformComponent, RenderMeshComponent>()
            .Each((e, ref transform, ref meshComp) =>
            {
                VulkanMeshAsset? mesh = meshManager.GetMesh(meshComp.MeshId);
                if (mesh == null || mesh.BlasDeviceAddress == 0) return;

                // Fix Line 211: Use ConvertToVulkanMatrix helper with fixed pin for fixed buffer field
                TransformMatrixKHR vulkanTransform = ConvertToVulkanMatrix(transform.WorldMatrix);

                instances.Add(new AccelerationStructureInstanceKHR
                {
                    Transform = vulkanTransform,
                    InstanceCustomIndex = (uint)e.Id,
                    Mask = 0xFF,
                    InstanceShaderBindingTableRecordOffset = 0,
                    Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr,
                    AccelerationStructureReference = mesh.BlasDeviceAddress
                });
            });

        return instances.ToArray();
    }

    // Fix Line 211: Copies System.Numerics.Matrix4x4 safely into fixed buffer field using fixed pointer
    private unsafe TransformMatrixKHR ConvertToVulkanMatrix(System.Numerics.Matrix4x4 m)
    {
        TransformMatrixKHR vulkanTransform = default;
        float* dst = vulkanTransform.Matrix;

        dst[0] = m.M11; dst[1] = m.M21; dst[2] = m.M31; dst[3] = m.M41;
        dst[4] = m.M12; dst[5] = m.M22; dst[6] = m.M32; dst[7] = m.M42;
        dst[8] = m.M13; dst[9] = m.M23; dst[10] = m.M33; dst[11] = m.M43;

        return vulkanTransform;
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

        Core.Tick(deltaTime);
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

    private RenderingAttachmentInfo CreateAttachmentInfo(ImageView view, ImageLayout layout, ClearValue clear)
        => new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearValue = clear };

    private RenderingAttachmentInfo CreateAttachmentInfo(ImageView view, ImageLayout layout, AttachmentLoadOp loadOp)
        => new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = loadOp, StoreOp = AttachmentStoreOp.Store };

    private void OnSwapchainResized(Extent2D extent) => DeferredPass.ResizeTargets(extent, Vulkan.FindDepthFormat(), BufferManager.ProbeBuffer, BufferManager.LightBuffer, BufferManager.LightBufferSize, BufferManager.CountsBuffer, BufferManager.CountsBufferSize);

    private void OnFramebufferResize(Vector2D<int> size) => PrimaryTarget.Swapchain.IsSizeDirty = true;
    private void InternalUpdate(double deltaTime) { OnUpdate((float)deltaTime); Input.Update(); }

    private unsafe void InternalClosing()
    {
        Vulkan.Vk.DeviceWaitIdle(Vulkan.Device);
        OnShutdown();

        Tlas?.Dispose();
        KhrAccel?.Dispose();
        DeferredPass.Dispose();
        ShadowPass.Dispose();

        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, DeferredSet0Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, GBufferMaterialSet0Layout, null);
        Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, ShadowSet1Layout, null);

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
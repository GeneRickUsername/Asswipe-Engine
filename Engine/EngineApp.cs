using System.Numerics;
using Asswipe.Engine;
using Asswipe.Engine.Components;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Systems;
using Silk.NET.Maths;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

namespace Asswipe.Engine;

public abstract class EngineApp : IDisposable
{
    protected IWindow Window { get; }
    protected VulkanContext Vulkan { get; private set; } = null!;
    protected VulkanSwapchain Swapchain { get; private set; } = null!;
    protected VulkanMeshManager MeshManager { get; private set; } = null!;
    protected VulkanPipelineBuilder PipelineBuilder { get; private set; } = null!;
    protected Core Core { get; private set; } = null!;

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
        Window.FramebufferResize += OnFramebufferResize;
    }

    private void OnFramebufferResize(Vector2D<int> newSize)
    {
        if (Swapchain != null) Swapchain.IsSizeDirty = true;
    }

    public void Run() => Window.Run();

    private void InternalLoad()
    {
        Vulkan = new VulkanContext(Window.Title, Window);
        Swapchain = new VulkanSwapchain(Vulkan, Window);
        MeshManager = new VulkanMeshManager(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice);
        Core = new Core(Vulkan.Vk, MeshManager, "Prototypes");

        string vertShaderGlsl = @"
#version 450

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;

layout(push_constant) uniform PushConstants {
    mat4 mvp;
} pc;

layout(location = 0) out vec3 fragColor;

void main() {
    gl_Position = pc.mvp * vec4(inPosition, 1.0);
    fragColor = inNormal;
}
";

        string fragShaderGlsl = @"
#version 450

layout(location = 0) in vec3 fragColor;
layout(location = 0) out vec4 outColor;

void main() {
    outColor = vec4(fragColor, 1.0);
}
";

        using var compiler = new RuntimeShaderCompiler();

        byte[] vertSpirv = compiler.CompileGlslToSpirv(vertShaderGlsl, "shader.vert", ShaderKind.VertexShader);
        byte[] fragSpirv = compiler.CompileGlslToSpirv(fragShaderGlsl, "shader.frag", ShaderKind.FragmentShader);

        PipelineBuilder = new VulkanPipelineBuilder(Vulkan.Vk, Vulkan.Device);
        PipelineBuilder.BuildPipeline(vertSpirv, fragSpirv, Swapchain.ImageFormat);

        var renderSystem = new VulkanRenderSystem(Vulkan.Vk, MeshManager);
        renderSystem.RegisterSystem(Core.World);

        OnStartup();
    }

    private void InternalUpdate(double deltaTime)
    {
        float dt = (float)deltaTime;
        OnUpdate(dt);
    }

    private unsafe void InternalRender(double deltaTime)
    {
        if (Window.FramebufferSize.X == 0 || Window.FramebufferSize.Y == 0) return;

        if (!Swapchain.BeginFrame(out CommandBuffer cmd)) return;

        // 1. Transition to ColorAttachment
        TransitionImageLayout(cmd, Swapchain.SwapchainImages[Swapchain.ImageIndex], ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);

        // 2. Set Dynamic States
        Viewport viewport = new Viewport { X = 0, Y = 0, Width = Swapchain.Extent.Width, Height = Swapchain.Extent.Height, MinDepth = 0.0f, MaxDepth = 1.0f };
        Vulkan.Vk.CmdSetViewport(cmd, 0, 1, &viewport);

        Rect2D scissor = new Rect2D { Extent = Swapchain.Extent };
        Vulkan.Vk.CmdSetScissor(cmd, 0, 1, &scissor);

        // 3. Begin Dynamic Rendering
        RenderingAttachmentInfo colorAttachment = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = Swapchain.SwapchainImageViews[Swapchain.ImageIndex],
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { Color = new ClearColorValue(0.1f, 0.1f, 0.12f, 1.0f) }
        };

        RenderingInfo renderingInfo = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D { Extent = Swapchain.Extent },
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorAttachment
        };

        Vulkan.Vk.CmdBeginRendering(cmd, &renderingInfo);

        // 4. BIND PIPELINE HERE
        Vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, PipelineBuilder.Pipeline);

        // 5. Calculate Projection with Vulkan Y-flip
        float aspectRatio = (float)Swapchain.Extent.Width / Swapchain.Extent.Height;
        Matrix4x4 view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4f, aspectRatio, 0.1f, 100f);
        proj.M22 *= -1; // Correct Vulkan clip space Y orientation

        Core.World.Set(new RenderFrameContextComponent
        {
            CommandBuffer = cmd,
            PipelineLayout = PipelineBuilder.PipelineLayout,
            ViewProjectionMatrix = view * proj
        });

        // 6. Execute Flecs Systems (VulkanRenderSystem draws meshes here)
        Core.Tick((float)deltaTime);

        Vulkan.Vk.CmdEndRendering(cmd);

        // 7. Transition to Present
        TransitionImageLayout(cmd, Swapchain.SwapchainImages[Swapchain.ImageIndex], ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr);

        Swapchain.EndFrame(cmd);
    }

    private unsafe void TransitionImageLayout(CommandBuffer cmd, Image image, ImageLayout oldLayout, ImageLayout newLayout)
    {
        ImageMemoryBarrier barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = ImageAspectFlags.ColorBit,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 1
            }
        };

        PipelineStageFlags sourceStage;
        PipelineStageFlags destinationStage;

        if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.ColorAttachmentOptimal)
        {
            barrier.SrcAccessMask = 0;
            barrier.DstAccessMask = AccessFlags.ColorAttachmentWriteBit;
            sourceStage = PipelineStageFlags.TopOfPipeBit;
            destinationStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        else if (oldLayout == ImageLayout.ColorAttachmentOptimal && newLayout == ImageLayout.PresentSrcKhr)
        {
            barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
            barrier.DstAccessMask = 0;
            sourceStage = PipelineStageFlags.ColorAttachmentOutputBit;
            destinationStage = PipelineStageFlags.BottomOfPipeBit;
        }
        else
        {
            throw new InvalidOperationException("[Vulkan] Unsupported layout transition!");
        }

        Vulkan.Vk.CmdPipelineBarrier(cmd, sourceStage, destinationStage, 0, 0, null, 0, null, 1, &barrier);
    }

    private void InternalClosing()
    {
        unsafe { Vulkan.Vk.DeviceWaitIdle(Vulkan.Device); }

        OnShutdown();

        PipelineBuilder.Dispose();
        MeshManager.Dispose();
        Core.Dispose();
        Swapchain.Dispose();
        Vulkan.Dispose();
    }

    protected virtual void OnStartup() { }
    protected virtual void OnUpdate(float deltaTime) { }
    protected virtual void OnShutdown() { }

    public void Dispose() => Window.Dispose();
}
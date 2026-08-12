using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Systems;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

namespace Asswipe.Engine;

public abstract class EngineApp : IDisposable
{
    protected IWindow Window { get; }
    protected VulkanContext Vulkan { get; private set; } = null!;
    protected VulkanSwapchain Swapchain { get; private set; } = null!;
    protected VulkanMeshManager MeshManager { get; private set; } = null!;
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
        if (Swapchain != null)
        {
            Swapchain.IsSizeDirty = true;
        }
    }

    public void Run()
    {
        Window.Run();
    }

    private void InternalLoad()
    {
        Vulkan = new VulkanContext(Window.Title, Window);
        Swapchain = new VulkanSwapchain(Vulkan, Window);

        MeshManager = new VulkanMeshManager(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice);
        Core = new Core(Vulkan.Vk, MeshManager, "Prototypes");

        var renderSystem = new VulkanRenderSystem(Vulkan.Vk, MeshManager);
        renderSystem.RegisterSystem(Core.World);

        OnStartup();
    }

    private void InternalUpdate(double deltaTime)
    {
        float dt = (float)deltaTime;

        OnUpdate(dt);
        Core.Tick(dt);
    }

    private void InternalRender(double deltaTime)
    {
        // Don't render when minimized
        if (Window.FramebufferSize.X == 0 || Window.FramebufferSize.Y == 0)
            return;

        // Skip frame if swapchain is out-of-date or undergoing recreation
        if (!Swapchain.BeginFrame(out CommandBuffer cmd))
            return;

        // Recalculate aspect ratio dynamically using active Swapchain Extent
        float aspectRatio = (float)Swapchain.Extent.Width / Swapchain.Extent.Height;
        Matrix4x4 view = Matrix4x4.CreateLookAt(new Vector3(0, 2, 5), Vector3.Zero, Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4f, aspectRatio, 0.1f, 100f);

        Core.World.Set(new RenderFrameContextComponent
        {
            CommandBuffer = cmd,
            PipelineLayout = GetGlobalPipelineLayout(),
            ViewProjectionMatrix = view * proj
        });

        Swapchain.EndFrame(cmd);
    }

    private void InternalClosing()
    {
        unsafe { Vulkan.Vk.DeviceWaitIdle(Vulkan.Device); }

        OnShutdown();

        MeshManager.Dispose();
        Core.Dispose();
        Swapchain.Dispose();
        Vulkan.Dispose();
    }

    protected virtual void OnStartup() { }
    protected virtual void OnUpdate(float deltaTime) { }
    protected virtual void OnShutdown() { }

    protected virtual PipelineLayout GetGlobalPipelineLayout() => default;

    public void Dispose()
    {
        Window.FramebufferResize -= OnFramebufferResize;
        Window.Dispose();
    }
}
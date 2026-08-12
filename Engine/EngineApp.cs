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
    }

    public void Run()
    {
        Window.Run();
    }

    private void InternalLoad()
    {
        // 1. Initialize Vulkan Backend & Subsystems
        Vulkan = new VulkanContext(Window.Title);
        MeshManager = new VulkanMeshManager(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice);
        Core = new Core(Vulkan.Vk, MeshManager, "Prototypes");

        // 2. Hook up Default Graphics Systems
        var renderSystem = new VulkanRenderSystem(Vulkan.Vk, MeshManager);
        renderSystem.RegisterSystem(Core.World);

        // 3. User scene logic initialization
        OnStartup();
    }

    private void InternalUpdate(double deltaTime)
    {
        float dt = (float)deltaTime;

        // Run user update step
        OnUpdate(dt);

        // Tick Flecs world logic & systems
        Core.Tick(dt);
    }

    private void InternalRender(double deltaTime)
    {
        CommandBuffer cmd = BeginFrame();

        // Supply current frame parameters to Flecs render systems
        Matrix4x4 view = Matrix4x4.CreateLookAt(new Vector3(0, 2, 5), Vector3.Zero, Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4f, (float)Window.Size.X / Window.Size.Y, 0.1f, 100f);

        Core.World.Set(new RenderFrameContextComponent
        {
            CommandBuffer = cmd,
            PipelineLayout = GetGlobalPipelineLayout(),
            ViewProjectionMatrix = view * proj
        });

        EndFrame(cmd);
    }

    private void InternalClosing()
    {
        unsafe { Vulkan.Vk.DeviceWaitIdle(Vulkan.Device); }

        OnShutdown();

        MeshManager.Dispose();
        Core.Dispose();
        Vulkan.Dispose();
    }

    // --- Extensible Engine Hooks for User Applications ---
    protected virtual void OnStartup() { }
    protected virtual void OnUpdate(float deltaTime) { }
    protected virtual void OnShutdown() { }

    // --- Mock Swapchain Hooks (Implement with actual Vulkan Swapchain) ---
    protected virtual CommandBuffer BeginFrame() => default;
    protected virtual PipelineLayout GetGlobalPipelineLayout() => default;
    protected virtual void EndFrame(CommandBuffer cmd) { }

    public void Dispose()
    {
        Window.Dispose();
    }
}
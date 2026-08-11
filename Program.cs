using System.Numerics;
using Asswipe.Engine;
using Asswipe.Engine.Components;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Systems;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

namespace Asswipe;

public class Program
{
    private static IWindow _window = null!;
    private static Vk _vk = null!;
    private static Device _device;
    private static PhysicalDevice _physicalDevice;

    private static Core _core = null!;
    private static VulkanMeshManager _meshManager = null!;
    private static VulkanRenderSystem _renderSystem = null!;

    public static void Main(string[] args)
    {
        var options = WindowOptions.DefaultVulkan;
        options.Size = new Vector2D<int>(1280, 720);
        options.Title = "Asswipe Engine - Flecs C# Vulkan Rasterizer";

        _window = Window.Create(options);
        _window.Load += OnLoad;
        _window.Update += OnUpdate;
        _window.Render += OnRender;
        _window.Closing += OnClosing;

        _window.Run();
    }

    private static void OnLoad()
    {
        _vk = Vk.GetApi();

        // Initialize Vulkan Instance, Device, Swapchain, and Pipelines
        InitializeVulkanContext(out _device, out _physicalDevice);

        // 1. Instantiate Core Subsystems
        _meshManager = new VulkanMeshManager(_vk, _device, _physicalDevice);
        _core = new Core(_vk, _meshManager, "Prototypes");

        // 2. Register Graphic Systems
        _renderSystem = new VulkanRenderSystem(_vk, _meshManager);
        _renderSystem.RegisterSystem(_core.World);

        // 3. Import dynamic OBJ/FBX Meshes into GPU Memory
        uint loadedMeshId = _meshManager.GetOrLoadMesh("Assets/Models/character.obj");

        // 4. Spawn Entities in Flecs from Blueprint
        var overrides = new Dictionary<string, object>
        {
            { "position", new Vector3(0, 0, -5f) }
        };

        var playerEntity = _core.SpawnFromPrototype("PlayerEntity", overrides);
        playerEntity.Set(new MeshComponent { MeshId = loadedMeshId, MaterialId = 1 });
    }

    private static void OnUpdate(double deltaTime)
    {
        // Run Flecs frame tick (System processing, logic updates)
        _core.Tick((float)deltaTime);
    }

    private static void OnRender(double deltaTime)
    {
        // Acquire current swapchain command buffer
        CommandBuffer cmd = BeginVulkanFrame();

        // Set camera matrices and frame parameters
        Matrix4x4 view = Matrix4x4.CreateLookAt(new Vector3(0, 2, 5), Vector3.Zero, Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4f, 1280f / 720f, 0.1f, 100f);

        _core.World.Set(new RenderFrameContextComponent
        {
            CommandBuffer = cmd,
            PipelineLayout = GetGlobalPipelineLayout(),
            ViewProjectionMatrix = view * proj
        });

        // Execute draw commands via Flecs systems
        EndVulkanFrame(cmd);
    }

    private static void OnClosing()
    {
        unsafe { _vk.DeviceWaitIdle(_device); }

        // Dynamic memory cleanup
        _meshManager.Dispose();
        _core.Dispose();

        CleanupVulkanContext();
        _window.Dispose();
    }

    // Mock Vulkan pipeline hooks
    private static unsafe void InitializeVulkanContext(out Device dev, out PhysicalDevice pDev)
    {
        // 1. Create Vulkan Instance
        ApplicationInfo appInfo = new ApplicationInfo
        {
            SType = StructureType.ApplicationInfo,
            PApplicationName = (byte*)System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi("Asswipe Engine"),
            EngineVersion = Vk.MakeVersion(1, 0, 0),
            ApiVersion = Vk.Version12
        };

        InstanceCreateInfo instanceInfo = new InstanceCreateInfo
        {
            SType = StructureType.InstanceCreateInfo,
            PApplicationInfo = &appInfo
        };

        _vk.CreateInstance(&instanceInfo, null, out Instance instance);

        // 2. Select First Physical Device (GPU)
        uint gpuCount = 0;
        _vk.EnumeratePhysicalDevices(instance, &gpuCount, null);
        if (gpuCount == 0) throw new Exception("No Vulkan capable GPU found.");

        PhysicalDevice* gpus = stackalloc PhysicalDevice[(int)gpuCount];
        _vk.EnumeratePhysicalDevices(instance, &gpuCount, gpus);
        pDev = gpus[0]; // Select primary GPU

        // 3. Find Graphics Queue Family
        uint queueFamilyCount = 0;
        _vk.GetPhysicalDeviceQueueFamilyProperties(pDev, &queueFamilyCount, null);
        QueueFamilyProperties* queueFamilies = stackalloc QueueFamilyProperties[(int)queueFamilyCount];
        _vk.GetPhysicalDeviceQueueFamilyProperties(pDev, &queueFamilyCount, queueFamilies);

        uint graphicsFamilyIndex = uint.MaxValue;
        for (uint i = 0; i < queueFamilyCount; i++)
        {
            if ((queueFamilies[i].QueueFlags & QueueFlags.GraphicsBit) != 0)
            {
                graphicsFamilyIndex = i;
                break;
            }
        }

        // 4. Create Logical Device
        float queuePriority = 1.0f;
        DeviceQueueCreateInfo queueCreateInfo = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = graphicsFamilyIndex,
            QueueCount = 1,
            PQueuePriorities = &queuePriority
        };

        DeviceCreateInfo deviceCreateInfo = new DeviceCreateInfo
        {
            SType = StructureType.DeviceCreateInfo,
            QueueCreateInfoCount = 1,
            PQueueCreateInfos = &queueCreateInfo
        };

        if (_vk.CreateDevice(pDev, &deviceCreateInfo, null, out dev) != Result.Success)
        {
            throw new Exception("Failed to create Vulkan logical device.");
        }

        System.Runtime.InteropServices.Marshal.FreeHGlobal((IntPtr)appInfo.PApplicationName);
    }

    private static CommandBuffer BeginVulkanFrame() => default;
    private static PipelineLayout GetGlobalPipelineLayout() => default;
    private static void EndVulkanFrame(CommandBuffer cmd) { }
    private static void CleanupVulkanContext() { }
}
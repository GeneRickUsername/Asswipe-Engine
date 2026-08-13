using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Windowing;

namespace Asswipe.Engine.Graphics;

public class VulkanContext : IDisposable
{
    public Vk Vk { get; }
    public Instance Instance { get; private set; }
    public KhrSurface khrSurface { get; private set; } = null!;
    public SurfaceKHR Surface { get; private set; }
    public PhysicalDevice PhysicalDevice { get; private set; }
    public Device Device { get; private set; }
    public Queue GraphicsQueue { get; private set; }
    public Queue PresentQueue { get; private set; }
    public uint GraphicsQueueFamilyIndex { get; private set; }
    public uint PresentQueueFamilyIndex { get; private set; }
    private readonly List<WindowTarget> _targets = new();
    public IReadOnlyList<WindowTarget> Targets => _targets;

    public VulkanContext(string appName, IWindow window)
    {
        Vk = Vk.GetApi();
        InitializeVulkan(appName, window);
        RegisterWindow(window);
    }

    public WindowTarget RegisterWindow(IWindow window)
    {
        var target = new WindowTarget(this, window);
        _targets.Add(target);
        return target;
    }

    private unsafe void InitializeVulkan(string appName, IWindow window)
    {
        // -------------------------------------------------------------
        // 1. Get Window Extensions & Create VkInstance
        // -------------------------------------------------------------
        IntPtr appNamePtr = Marshal.StringToHGlobalAnsi(appName);
        IntPtr engineNamePtr = Marshal.StringToHGlobalAnsi("Asswipe Engine");

        ApplicationInfo appInfo = new ApplicationInfo
        {
            SType = StructureType.ApplicationInfo,
            PApplicationName = (byte*)appNamePtr,
            ApplicationVersion = Vk.MakeVersion(1, 0, 0),
            PEngineName = (byte*)engineNamePtr,
            EngineVersion = Vk.MakeVersion(1, 0, 0),
            ApiVersion = Vk.Version13
        };

        // Retrieve required instance surface extensions from Silk.NET Window
        byte** requiredExtensions = window.VkSurface!.GetRequiredExtensions(out uint extensionCount);

        InstanceCreateInfo instanceInfo = new InstanceCreateInfo
        {
            SType = StructureType.InstanceCreateInfo,
            PApplicationInfo = &appInfo,
            EnabledExtensionCount = extensionCount,
            PpEnabledExtensionNames = requiredExtensions,
            EnabledLayerCount = 0,
            PpEnabledLayerNames = null
        };

        if (Vk.CreateInstance(&instanceInfo, null, out var instance) != Result.Success)
        {
            Marshal.FreeHGlobal(appNamePtr);
            Marshal.FreeHGlobal(engineNamePtr);
            throw new Exception("[Vulkan Context] Failed to create Vulkan Instance.");
        }
        Instance = instance;

        Marshal.FreeHGlobal(appNamePtr);
        Marshal.FreeHGlobal(engineNamePtr);

        // -------------------------------------------------------------
        // 2. Load KhrSurface Extension & Create Surface Handle
        // -------------------------------------------------------------
        if (!Vk.TryGetInstanceExtension(Instance, out KhrSurface khrSurfaceCreate))
        {
            throw new Exception("[Vulkan Context] VK_KHR_surface extension not found.");
        }

        khrSurface = khrSurfaceCreate;
        Surface = window.VkSurface.Create<AllocationCallbacks>(Instance.ToHandle(), null).ToSurface();

        // -------------------------------------------------------------
        // 3. Select Discrete GPU
        // -------------------------------------------------------------
        PhysicalDevice = SelectGPU(Instance);

        // -------------------------------------------------------------
        // 4. Find Graphics and Present Queue Families
        // -------------------------------------------------------------
        uint queueFamilyCount = 0;
        Vk.GetPhysicalDeviceQueueFamilyProperties(PhysicalDevice, &queueFamilyCount, null);
        QueueFamilyProperties* queueFamilies = stackalloc QueueFamilyProperties[(int)queueFamilyCount];
        Vk.GetPhysicalDeviceQueueFamilyProperties(PhysicalDevice, &queueFamilyCount, queueFamilies);

        GraphicsQueueFamilyIndex = uint.MaxValue;
        PresentQueueFamilyIndex = uint.MaxValue;

        for (uint i = 0; i < queueFamilyCount; i++)
        {
            // Check Graphics Support
            if ((queueFamilies[i].QueueFlags & QueueFlags.GraphicsBit) != 0)
            {
                GraphicsQueueFamilyIndex = i;
            }

            // Check Presentation Support via KhrSurface instance method
            khrSurface.GetPhysicalDeviceSurfaceSupport(PhysicalDevice, i, Surface, out var presentSupport);
            if (presentSupport)
            {
                PresentQueueFamilyIndex = i;
            }

            if (GraphicsQueueFamilyIndex != uint.MaxValue && PresentQueueFamilyIndex != uint.MaxValue)
            {
                break;
            }
        }

        if (GraphicsQueueFamilyIndex == uint.MaxValue || PresentQueueFamilyIndex == uint.MaxValue)
        {
            throw new Exception("[Vulkan Context] Selected GPU does not support both Graphics and Present queues.");
        }

        // -------------------------------------------------------------
        // 5. Create Logical Device with Swapchain Extension
        // -------------------------------------------------------------
        HashSet<uint> uniqueQueueFamilies = new() { GraphicsQueueFamilyIndex, PresentQueueFamilyIndex };
        DeviceQueueCreateInfo* queueCreateInfos = stackalloc DeviceQueueCreateInfo[uniqueQueueFamilies.Count];

        float queuePriority = 1.0f;
        int queueInfoIdx = 0;
        foreach (var familyIdx in uniqueQueueFamilies)
        {
            queueCreateInfos[queueInfoIdx++] = new DeviceQueueCreateInfo
            {
                SType = StructureType.DeviceQueueCreateInfo,
                QueueFamilyIndex = familyIdx,
                QueueCount = 1,
                PQueuePriorities = &queuePriority
            };
        }

        byte* swapchainExtensionName = (byte*)Marshal.StringToHGlobalAnsi(KhrSwapchain.ExtensionName);

        DeviceCreateInfo deviceCreateInfo = new DeviceCreateInfo
        {
            SType = StructureType.DeviceCreateInfo,
            QueueCreateInfoCount = (uint)uniqueQueueFamilies.Count,
            PQueueCreateInfos = queueCreateInfos,
            EnabledExtensionCount = 1,
            PpEnabledExtensionNames = &swapchainExtensionName
        };

        if (Vk.CreateDevice(PhysicalDevice, &deviceCreateInfo, null, out var device) != Result.Success)
        {
            Marshal.FreeHGlobal((IntPtr)swapchainExtensionName);
            throw new Exception("[Vulkan Context] Failed to create Vulkan Logical Device.");
        }
        Device = device;
        Marshal.FreeHGlobal((IntPtr)swapchainExtensionName);

        // Fetch Queue Handles
        Vk.GetDeviceQueue(Device, GraphicsQueueFamilyIndex, 0, out var gQueue);
        GraphicsQueue = gQueue;

        Vk.GetDeviceQueue(Device, PresentQueueFamilyIndex, 0, out var pQueue);
        PresentQueue = pQueue;
    }

    private unsafe PhysicalDevice SelectGPU(Instance instance)
    {
        uint gpuCount = 0;
        Vk.EnumeratePhysicalDevices(instance, &gpuCount, null);
        if (gpuCount == 0) throw new Exception("[Vulkan Context] No physical GPUs found.");

        PhysicalDevice* gpus = stackalloc PhysicalDevice[(int)gpuCount];
        Vk.EnumeratePhysicalDevices(instance, &gpuCount, gpus);

        for (int i = 0; i < gpuCount; i++)
        {
            Vk.GetPhysicalDeviceProperties(gpus[i], out var properties);
            if (properties.DeviceType == PhysicalDeviceType.DiscreteGpu)
                return gpus[i];
        }

        return gpus[0];
    }

    public void Dispose()
    {
        unsafe
        {
            if (Device.Handle != 0) Vk.DestroyDevice(Device, null);
            if (Surface.Handle != 0 && khrSurface != null)
            {
                khrSurface.DestroySurface(Instance, Surface, null);
            }
            khrSurface?.Dispose();
            if (Instance.Handle != 0) Vk.DestroyInstance(Instance, null);
        }
        foreach (var target in _targets)
        {
            target.Dispose();
        }
        Vk.Dispose();
    }
}
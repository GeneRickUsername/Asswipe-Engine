using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics;

public class VulkanContext : IDisposable
{
    public Vk Vk { get; }
    public Instance Instance { get; private set; }
    public SurfaceKHR Surface { get; private set; }
    public PhysicalDevice PhysicalDevice { get; private set; }
    public Device Device { get; private set; }
    public Queue GraphicsQueue { get; private set; }
    public Queue PresentQueue { get; private set; }
    public uint GraphicsQueueFamilyIndex { get; private set; }
    public uint PresentQueueFamilyIndex { get; private set; }

    public VulkanContext(string appName)
    {
        Vk = Vk.GetApi();
        InitializeVulkan(appName);
    }

    private unsafe void InitializeVulkan(string appName)
    {
        // -------------------------------------------------------------
        // 1. Create Application Info & Instance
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
            ApiVersion = Vk.Version13 // Use Vulkan 1.3 features if available
        };

        InstanceCreateInfo instanceInfo = new InstanceCreateInfo
        {
            SType = StructureType.InstanceCreateInfo,
            PApplicationInfo = &appInfo,
            EnabledExtensionCount = 0,
            PpEnabledExtensionNames = null,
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
        // 2. Query & Select Discrete GPU
        // -------------------------------------------------------------
        PhysicalDevice = SelectGPU(Instance);

        // Print selected GPU Name for verification
        Vk.GetPhysicalDeviceProperties(PhysicalDevice, out PhysicalDeviceProperties props);
        byte* namePtr = props.DeviceName;
        string gpuName = Marshal.PtrToStringAnsi((IntPtr)namePtr)!;
        Console.WriteLine($"[Vulkan Context] Selected GPU: {gpuName} ({props.DeviceType})");

        // -------------------------------------------------------------
        // 3. Find Graphics Queue Family
        // -------------------------------------------------------------
        uint queueFamilyCount = 0;
        Vk.GetPhysicalDeviceQueueFamilyProperties(PhysicalDevice, &queueFamilyCount, null);
        QueueFamilyProperties* queueFamilies = stackalloc QueueFamilyProperties[(int)queueFamilyCount];
        Vk.GetPhysicalDeviceQueueFamilyProperties(PhysicalDevice, &queueFamilyCount, queueFamilies);

        GraphicsQueueFamilyIndex = uint.MaxValue;
        for (uint i = 0; i < queueFamilyCount; i++)
        {
            if ((queueFamilies[i].QueueFlags & QueueFlags.GraphicsBit) != 0)
            {
                GraphicsQueueFamilyIndex = i;
                break;
            }
        }

        if (GraphicsQueueFamilyIndex == uint.MaxValue)
        {
            throw new Exception("[Vulkan Context] Selected GPU does not support a graphics queue.");
        }

        // -------------------------------------------------------------
        // 4. Create Logical Device
        // -------------------------------------------------------------
        float queuePriority = 1.0f;
        DeviceQueueCreateInfo queueCreateInfo = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = GraphicsQueueFamilyIndex,
            QueueCount = 1,
            PQueuePriorities = &queuePriority
        };

        DeviceCreateInfo deviceCreateInfo = new DeviceCreateInfo
        {
            SType = StructureType.DeviceCreateInfo,
            QueueCreateInfoCount = 1,
            PQueueCreateInfos = &queueCreateInfo
        };

        if (Vk.CreateDevice(PhysicalDevice, &deviceCreateInfo, null, out var device) != Result.Success)
        {
            throw new Exception("[Vulkan Context] Failed to create Vulkan Logical Device.");
        }
        Device = device;

        // Fetch Queue Handle
        Vk.GetDeviceQueue(Device, GraphicsQueueFamilyIndex, 0, out var queue);
        GraphicsQueue = queue;
    }

    /// <summary>
    /// Enumerates physical devices and picks the Discrete GPU (e.g., NVIDIA/AMD dedicated card).
    /// Falls back to Integrated GPU (Intel Iris/AMD APU) if no discrete card is found.
    /// </summary>
    private unsafe PhysicalDevice SelectGPU(Instance instance)
    {
        uint gpuCount = 0;
        Vk.EnumeratePhysicalDevices(instance, &gpuCount, null);

        if (gpuCount == 0)
        {
            throw new Exception("[Vulkan Context] No Vulkan-compatible physical devices found.");
        }

        PhysicalDevice* gpus = stackalloc PhysicalDevice[(int)gpuCount];
        Vk.EnumeratePhysicalDevices(instance, &gpuCount, gpus);

        PhysicalDevice? discreteGpu = null;
        PhysicalDevice? integratedGpu = null;

        for (int i = 0; i < gpuCount; i++)
        {
            PhysicalDevice gpu = gpus[i];
            Vk.GetPhysicalDeviceProperties(gpu, out PhysicalDeviceProperties properties);

            // Priority 1: Pick Discrete GPU (Dedicated Card)
            if (properties.DeviceType == PhysicalDeviceType.DiscreteGpu)
            {
                discreteGpu = gpu;
                break; // Immediate match found!
            }

            // Priority 2: Hold Integrated GPU as fallback
            if (properties.DeviceType == PhysicalDeviceType.IntegratedGpu && integratedGpu == null)
            {
                integratedGpu = gpu;
            }
        }

        // Return Discrete GPU first, then fallback to Integrated, then any primary GPU device
        if (discreteGpu.HasValue) return discreteGpu.Value;
        if (integratedGpu.HasValue) return integratedGpu.Value;

        return gpus[0];
    }

    public void Dispose()
    {
        unsafe
        {
            if (Device.Handle != 0) Vk.DestroyDevice(Device, null);
            if (Instance.Handle != 0) Vk.DestroyInstance(Instance, null);
        }
        Vk.Dispose();
    }
}
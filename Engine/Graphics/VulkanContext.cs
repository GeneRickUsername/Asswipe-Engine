using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics;

public class VulkanContext : IDisposable
{
    public Vk Vk { get; }
    public Instance Instance { get; private set; }
    public PhysicalDevice PhysicalDevice { get; private set; }
    public Device Device { get; private set; }
    public Queue GraphicsQueue { get; private set; }
    public uint GraphicsQueueFamilyIndex { get; private set; }

    public VulkanContext(string appName)
    {
        Vk = Vk.GetApi();
        InitializeVulkan(appName);
    }

    private unsafe void InitializeVulkan(string appName)
    {
        IntPtr appNamePtr = Marshal.StringToHGlobalAnsi(appName);

        ApplicationInfo appInfo = new ApplicationInfo
        {
            SType = StructureType.ApplicationInfo,
            PApplicationName = (byte*)appNamePtr,
            EngineVersion = Vk.MakeVersion(1, 0, 0),
            ApiVersion = Vk.Version12
        };

        InstanceCreateInfo instanceInfo = new InstanceCreateInfo
        {
            SType = StructureType.InstanceCreateInfo,
            PApplicationInfo = &appInfo
        };

        if (Vk.CreateInstance(&instanceInfo, null, out var instance) != Result.Success)
        {
            Marshal.FreeHGlobal(appNamePtr);
            throw new Exception("Failed to create Vulkan Instance.");
        }
        Instance = instance;
        Marshal.FreeHGlobal(appNamePtr);

        // 2. Select GPU
        uint gpuCount = 0;
        Vk.EnumeratePhysicalDevices(Instance, &gpuCount, null);
        if (gpuCount == 0) throw new Exception("No Vulkan capable GPU found.");

        PhysicalDevice* gpus = stackalloc PhysicalDevice[(int)gpuCount];
        Vk.EnumeratePhysicalDevices(Instance, &gpuCount, gpus);
        PhysicalDevice = gpus[0];

        // 3. Queue Family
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

        // 4. Logical Device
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
            throw new Exception("Failed to create Vulkan logical device.");
        }
        Device = device;

        // Fetch queue handle
        Vk.GetDeviceQueue(Device, GraphicsQueueFamilyIndex, 0, out var queue);
        GraphicsQueue = queue;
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
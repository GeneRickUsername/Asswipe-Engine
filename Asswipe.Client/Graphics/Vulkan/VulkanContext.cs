using System.Runtime.InteropServices;

using Asswipe.Engine;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan.Extensions.EXT;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

namespace Asswipe.Client.Graphics.Vulkan;

public unsafe class VulkanContext : EngineClass, IDisposable
{
    public WindowTarget PrimaryTarget { get; private set; } = null!;
    public Vk Vk { get; private set; }
    public Instance Instance { get; private set; }
    public KhrSurface khrSurface { get; private set; } = null!;
    public SurfaceKHR Surface { get; private set; }
    public PhysicalDevice PhysicalDevice { get; private set; }
    public Device Device { get; private set; }
    public Sampler LinearSampler { get; private set; }
    public Queue GraphicsQueue { get; private set; }
    public Queue PresentQueue { get; private set; }
    public uint GraphicsQueueFamilyIndex { get; private set; }
    public uint PresentQueueFamilyIndex { get; private set; }

    // Expose CommandPool and DescriptorPool
    public CommandPool CommandPool { get; private set; }
    public DescriptorPool DescriptorPool { get; private set; }

    private readonly List<WindowTarget> _targets = new();
    public IReadOnlyList<WindowTarget> Targets => _targets;
    private ExtDebugUtils? _debugUtils;

    public KhrWin32Surface khrWin32Surface { get; private set; } = null!;

    public VulkanContext(string appName, nint hwnd, uint width, uint height)
    {
        Vk = Vk.GetApi();
        InitializeVulkan(appName, hwnd);

        // Setup primary window target with the given dimensions
        PrimaryTarget = new WindowTarget(this, width, height);
        _targets.Add(PrimaryTarget);
    }

    private unsafe void InitializeVulkan(string appName, nint hwnd)
    {
        // -------------------------------------------------------------
        // 1. Gather Extensions & Setup Instance Creation
        // -------------------------------------------------------------
        const string validationLayer = "VK_LAYER_KHRONOS_validation";
        bool enableValidation = CheckValidationLayerSupport(Vk, validationLayer);

        string[] layers = enableValidation ? [validationLayer] : [];

        // Manually specify required surface extensions for Win32 instead of querying window.VkSurface
        string[] extensions = new string[]
        {
            KhrSurface.ExtensionName,
            KhrWin32Surface.ExtensionName,
            ExtDebugUtils.ExtensionName
        };

        DebugUtilsMessengerCreateInfoEXT debugCreateInfo = new()
        {
            SType = StructureType.DebugUtilsMessengerCreateInfoExt,
            MessageSeverity = DebugUtilsMessageSeverityFlagsEXT.VerboseBitExt |
                              DebugUtilsMessageSeverityFlagsEXT.WarningBitExt |
                              DebugUtilsMessageSeverityFlagsEXT.ErrorBitExt,
            MessageType = DebugUtilsMessageTypeFlagsEXT.GeneralBitExt |
                          DebugUtilsMessageTypeFlagsEXT.ValidationBitExt |
                          DebugUtilsMessageTypeFlagsEXT.PerformanceBitExt,
            PfnUserCallback = (DebugUtilsMessengerCallbackFunctionEXT)DebugCallback
        };

        byte** pLayers = (byte**)SilkMarshal.StringArrayToPtr(layers);
        byte** pExtensions = (byte**)SilkMarshal.StringArrayToPtr(extensions);
        nint engineNamePtr = Marshal.StringToHGlobalAnsi("Asswipe Engine");
        nint appNamePtr = Marshal.StringToHGlobalAnsi(appName);

        ApplicationInfo appInfo = new()
        {
            SType = StructureType.ApplicationInfo,
            PApplicationName = (byte*)appNamePtr,
            ApplicationVersion = Vk.MakeVersion(1, 0, 0),
            PEngineName = (byte*)engineNamePtr,
            EngineVersion = Vk.MakeVersion(1, 0, 0),
            ApiVersion = Vk.Version13
        };

        InstanceCreateInfo instanceInfo = new()
        {
            SType = StructureType.InstanceCreateInfo,
            PNext = &debugCreateInfo,
            PApplicationInfo = &appInfo,
            EnabledLayerCount = (uint)layers.Length,
            PpEnabledLayerNames = pLayers,
            EnabledExtensionCount = (uint)extensions.Length,
            PpEnabledExtensionNames = pExtensions
        };

        if (Vk.CreateInstance(&instanceInfo, null, out var instance) != Result.Success)
        {
            SilkMarshal.Free((nint)pLayers);
            SilkMarshal.Free((nint)pExtensions);
            Marshal.FreeHGlobal(appNamePtr);
            Marshal.FreeHGlobal(engineNamePtr);
            throw new Exception("[Vulkan Context] Failed to create Vulkan Instance.");
        }
        Instance = instance;

        SilkMarshal.Free((nint)pLayers);
        SilkMarshal.Free((nint)pExtensions);
        Marshal.FreeHGlobal(appNamePtr);
        Marshal.FreeHGlobal(engineNamePtr);

        // -------------------------------------------------------------
        // 2. Register Debug Messenger & Load Win32 Surface Extension
        // -------------------------------------------------------------
        if (Vk.TryGetInstanceExtension(Instance, out ExtDebugUtils? debugUtils))
        {
            _debugUtils = debugUtils;
            _debugUtils?.CreateDebugUtilsMessenger(Instance, &debugCreateInfo, null, out var _debugMessenger);
        }

        if (!Vk.TryGetInstanceExtension(Instance, out KhrSurface khrSurfaceCreate))
        {
            throw new Exception("[Vulkan Context] VK_KHR_surface extension not found.");
        }
        khrSurface = khrSurfaceCreate;

        if (!Vk.TryGetInstanceExtension(Instance, out KhrWin32Surface khrWin32SurfaceCreate))
        {
            throw new Exception("[Vulkan Context] VK_KHR_win32_surface extension not found.");
        }
        khrWin32Surface = khrWin32SurfaceCreate;

        // Create Win32 Vulkan Surface directly from Avalonia's HWND
        nint hInstance = Marshal.GetHINSTANCE(typeof(VulkanContext).Module);
        Win32SurfaceCreateInfoKHR createInfo = new()
        {
            SType = StructureType.Win32SurfaceCreateInfoKhr,
            Hwnd = hwnd,
            Hinstance = hInstance
        };

        if (khrWin32Surface.CreateWin32Surface(Instance, &createInfo, null, out var surface) != Result.Success)
        {
            throw new Exception("[Vulkan Context] Failed to create Win32 Vulkan Surface.");
        }
        Surface = surface;

        // -------------------------------------------------------------
        // 3. Select Discrete GPU & Query Queue Families
        // -------------------------------------------------------------
        PhysicalDevice = SelectGPU(Instance);

        uint queueFamilyCount = 0;
        Vk.GetPhysicalDeviceQueueFamilyProperties(PhysicalDevice, &queueFamilyCount, null);
        QueueFamilyProperties* queueFamilies = stackalloc QueueFamilyProperties[(int)queueFamilyCount];
        Vk.GetPhysicalDeviceQueueFamilyProperties(PhysicalDevice, &queueFamilyCount, queueFamilies);

        GraphicsQueueFamilyIndex = uint.MaxValue;
        PresentQueueFamilyIndex = uint.MaxValue;

        for (uint i = 0; i < queueFamilyCount; i++)
        {
            if ((queueFamilies[i].QueueFlags & QueueFlags.GraphicsBit) != 0)
            {
                GraphicsQueueFamilyIndex = i;
            }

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
        // 4. Create Logical Device
        // -------------------------------------------------------------
        HashSet<uint> uniqueQueueFamilies = [GraphicsQueueFamilyIndex, PresentQueueFamilyIndex];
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

        PhysicalDeviceVulkan13Features features13 = new()
        {
            SType = StructureType.PhysicalDeviceVulkan13Features,
            DynamicRendering = true,
            ShaderDemoteToHelperInvocation = true
        };

        byte** deviceExtensions = stackalloc byte*[4];
        deviceExtensions[0] = (byte*)Marshal.StringToHGlobalAnsi(KhrSwapchain.ExtensionName);
        deviceExtensions[1] = (byte*)Marshal.StringToHGlobalAnsi("VK_KHR_ray_query");
        deviceExtensions[2] = (byte*)Marshal.StringToHGlobalAnsi("VK_KHR_acceleration_structure");
        deviceExtensions[3] = (byte*)Marshal.StringToHGlobalAnsi("VK_KHR_deferred_host_operations"); //

        PhysicalDeviceFeatures deviceFeatures = new()
        {
            SamplerAnisotropy = true,
        };

        PhysicalDeviceRayQueryFeaturesKHR rayQueryFeatures = new()
        {
            SType = StructureType.PhysicalDeviceRayQueryFeaturesKhr,
            RayQuery = true,
            PNext = &features13,
        };

        PhysicalDeviceAccelerationStructureFeaturesKHR asFeatures = new()
        {
            SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr,
            AccelerationStructure = true,
            PNext = &rayQueryFeatures
        };

        PhysicalDeviceBufferDeviceAddressFeatures bufferDeviceAddressFeatures = new()
        {
            SType = StructureType.PhysicalDeviceBufferDeviceAddressFeatures,
            BufferDeviceAddress = true,
            PNext = &asFeatures,
        };

        PhysicalDeviceRayTracingPipelineFeaturesKHR rayTracingFeatures = new()
        {
            SType = StructureType.PhysicalDeviceRayTracingPipelineFeaturesKhr,
            RayTracingPipeline = true,
            PNext = &bufferDeviceAddressFeatures
        };

        DeviceCreateInfo deviceCreateInfo = new()
        {
            SType = StructureType.DeviceCreateInfo,
            PNext = &rayTracingFeatures,
            QueueCreateInfoCount = (uint)uniqueQueueFamilies.Count,
            PQueueCreateInfos = queueCreateInfos,
            EnabledExtensionCount = 4,
            PpEnabledExtensionNames = deviceExtensions,
            PEnabledFeatures = &deviceFeatures,
        };

        if (Vk.CreateDevice(PhysicalDevice, &deviceCreateInfo, null, out var device) != Result.Success)
        {
            for (int i = 0; i < 4; i++) Marshal.FreeHGlobal((nint)deviceExtensions[i]);
            throw new Exception("[Vulkan Context] Failed to create Vulkan Logical Device.");
        }

        Device = device;
        for (int i = 0; i < 4; i++) Marshal.FreeHGlobal((nint)deviceExtensions[i]);

        Vk.GetDeviceQueue(Device, GraphicsQueueFamilyIndex, 0, out var gQueue);
        GraphicsQueue = gQueue;

        Vk.GetDeviceQueue(Device, PresentQueueFamilyIndex, 0, out var pQueue);
        PresentQueue = pQueue;

        // -------------------------------------------------------------
        // 5. Create Command Pool & Descriptor Pool
        // -------------------------------------------------------------
        CommandPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.CommandPoolCreateInfo,
            QueueFamilyIndex = GraphicsQueueFamilyIndex,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit
        };

        if (Vk.CreateCommandPool(Device, &poolInfo, null, out var cmdPool) != Result.Success)
        {
            throw new Exception("[Vulkan Context] Failed to create Command Pool.");
        }
        CommandPool = cmdPool;

        DescriptorPoolSize* poolSizes = stackalloc DescriptorPoolSize[5]
        {
            new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, DescriptorCount = 1000 },
            new() { Type = DescriptorType.StorageBuffer, DescriptorCount = 1000 },
            new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 1000 },
            new DescriptorPoolSize { Type = DescriptorType.AccelerationStructureKhr, DescriptorCount = 1000 },
            new() { Type = DescriptorType.StorageImage, DescriptorCount = 100 }
        };

        DescriptorPoolCreateInfo descriptorPoolInfo = new()
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            PoolSizeCount = 5,
            PPoolSizes = poolSizes,
            MaxSets = 1000,
            Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit
        };

        if (Vk.CreateDescriptorPool(Device, &descriptorPoolInfo, null, out var descPool) != Result.Success)
        {
            throw new Exception("[Vulkan Context] Failed to create Descriptor Pool.");
        }
        DescriptorPool = descPool;
    }

    /// <summary>
    /// Executes a single-time command buffer for operations like staging memory copy to textures.
    /// </summary>
    public void ExecuteSingleTimeCommands(Action<CommandBuffer> action)
    {
        CommandBufferAllocateInfo allocInfo = new()
        {
            SType = StructureType.CommandBufferAllocateInfo,
            Level = CommandBufferLevel.Primary,
            CommandPool = CommandPool,
            CommandBufferCount = 1
        };

        Vk.AllocateCommandBuffers(Device, &allocInfo, out CommandBuffer cmdBuffer);

        CommandBufferBeginInfo beginInfo = new()
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };

        Vk.BeginCommandBuffer(cmdBuffer, &beginInfo);
        action(cmdBuffer);
        Vk.EndCommandBuffer(cmdBuffer);

        SubmitInfo submitInfo = new()
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &cmdBuffer
        };

        Vk.QueueSubmit(GraphicsQueue, 1, &submitInfo, default);
        Vk.QueueWaitIdle(GraphicsQueue);

        Vk.FreeCommandBuffers(Device, CommandPool, 1, &cmdBuffer);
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

    private static uint DebugCallback(
        DebugUtilsMessageSeverityFlagsEXT severity,
        DebugUtilsMessageTypeFlagsEXT types,
        DebugUtilsMessengerCallbackDataEXT* pCallbackData,
        void* pUserData)
    {
        string message = Marshal.PtrToStringAnsi((nint)pCallbackData->PMessage) ?? "Unknown Vulkan Warning";

        if (severity.HasFlag(DebugUtilsMessageSeverityFlagsEXT.ErrorBitExt))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"[Vulkan Validation ERROR]: {message}");
            Console.ResetColor();
        }
        else if (severity.HasFlag(DebugUtilsMessageSeverityFlagsEXT.WarningBitExt))
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[Vulkan Validation WARNING]: {message}");
            Console.ResetColor();
        }

        return Vk.False;
    }

    public void Dispose()
    {
        foreach (var target in _targets)
        {
            target.Dispose();
        }
        unsafe
        {
            if (DescriptorPool.Handle != 0) Vk.DestroyDescriptorPool(Device, DescriptorPool, null);
            if (CommandPool.Handle != 0) Vk.DestroyCommandPool(Device, CommandPool, null);
            if (Device.Handle != 0) Vk.DestroyDevice(Device, null);
            if (Surface.Handle != 0 && khrSurface != null)
            {
                khrSurface.DestroySurface(Instance, Surface, null);
            }
            khrSurface?.Dispose();
            if (Instance.Handle != 0) Vk.DestroyInstance(Instance, null);
        }
        Vk.Dispose();
    }

    private unsafe bool CheckValidationLayerSupport(Vk vk, string layerName)
    {
        uint layerCount = 0;
        vk.EnumerateInstanceLayerProperties(&layerCount, null);

        LayerProperties* availableLayers = stackalloc LayerProperties[(int)layerCount];
        vk.EnumerateInstanceLayerProperties(&layerCount, availableLayers);

        for (int i = 0; i < layerCount; i++)
        {
            string currentLayer = SilkMarshal.PtrToString((nint)availableLayers[i].LayerName);
            if (currentLayer == layerName)
            {
                return true;
            }
        }

        return false;
    }

    public Format FindDepthFormat()
    {
        Format[] candidates = new[]
        {
            Format.D32Sfloat,
            Format.D32SfloatS8Uint,
            Format.D24UnormS8Uint
        };

        foreach (Format format in candidates)
        {
            Vk.GetPhysicalDeviceFormatProperties(PhysicalDevice, format, out FormatProperties props);

            if ((props.OptimalTilingFeatures & FormatFeatureFlags.DepthStencilAttachmentBit) != 0)
            {
                return format;
            }
        }

        throw new Exception("[Vulkan] Failed to find a supported depth-stencil format!");
    }
}

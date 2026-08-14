using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.EXT;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Windowing;

namespace Asswipe.Engine.Graphics;

public unsafe class VulkanContext : IDisposable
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
    private ExtDebugUtils? _debugUtils;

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
        // 1. Gather Extensions & Setup Instance Creation
        // -------------------------------------------------------------
        const string validationLayer = "VK_LAYER_KHRONOS_validation";
        bool enableValidation = CheckValidationLayerSupport(Vk, validationLayer);

        if (!enableValidation)
        {
            Console.WriteLine("[Vulkan Warning] Validation layer requested but not available. Running without validation.");
        }

        string[] layers = enableValidation ? [validationLayer] : [];

        // Retrieve surface extensions from Silk.NET window and append DebugUtils
        byte** windowExtensions = window.VkSurface!.GetRequiredExtensions(out uint windowExtCount);
        string[] extensions = new string[windowExtCount + 1];
        for (int i = 0; i < windowExtCount; i++)
        {
            extensions[i] = SilkMarshal.PtrToString((IntPtr)windowExtensions[i]);
        }
        extensions[windowExtCount] = ExtDebugUtils.ExtensionName;

        // Configure Debug Messenger Create Info (Attached to instance PNext to catch creation errors)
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
        IntPtr engineNamePtr = Marshal.StringToHGlobalAnsi("Asswipe Engine");
        IntPtr appNamePtr = Marshal.StringToHGlobalAnsi(appName);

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
            SilkMarshal.Free((IntPtr)pLayers);
            SilkMarshal.Free((IntPtr)pExtensions);
            Marshal.FreeHGlobal(appNamePtr);
            Marshal.FreeHGlobal(engineNamePtr);
            throw new Exception("[Vulkan Context] Failed to create Vulkan Instance with Validation Layers.");
        }
        Instance = instance;

        // Free temporary string pointers used during creation
        SilkMarshal.Free((IntPtr)pLayers);
        SilkMarshal.Free((IntPtr)pExtensions);
        Marshal.FreeHGlobal(appNamePtr);
        Marshal.FreeHGlobal(engineNamePtr);

        // -------------------------------------------------------------
        // 2. Register Debug Messenger & Load KhrSurface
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
        Surface = window.VkSurface.Create<AllocationCallbacks>(Instance.ToHandle(), null).ToSurface();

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
        // 4. Create Logical Device (with Swapchain & Dynamic Rendering)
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

        // Enable Vulkan 1.3 Dynamic Rendering Feature on Logical Device
        PhysicalDeviceDynamicRenderingFeatures dynamicRenderingFeatures = new()
        {
            SType = StructureType.PhysicalDeviceDynamicRenderingFeatures,
            DynamicRendering = true
        };

        byte* swapchainExtensionName = (byte*)Marshal.StringToHGlobalAnsi(KhrSwapchain.ExtensionName);

        DeviceCreateInfo deviceCreateInfo = new()
        {
            SType = StructureType.DeviceCreateInfo,
            PNext = &dynamicRenderingFeatures,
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

    private static uint DebugCallback(
        DebugUtilsMessageSeverityFlagsEXT severity,
        DebugUtilsMessageTypeFlagsEXT types,
        DebugUtilsMessengerCallbackDataEXT* pCallbackData,
        void* pUserData)
    {
        string message = Marshal.PtrToStringAnsi((IntPtr)pCallbackData->PMessage) ?? "Unknown Vulkan Warning";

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

    private unsafe bool CheckValidationLayerSupport(Vk vk, string layerName)
    {
        uint layerCount = 0;
        vk.EnumerateInstanceLayerProperties(&layerCount, null);

        LayerProperties* availableLayers = stackalloc LayerProperties[(int)layerCount];
        vk.EnumerateInstanceLayerProperties(&layerCount, availableLayers);

        for (int i = 0; i < layerCount; i++)
        {
            string currentLayer = SilkMarshal.PtrToString((IntPtr)availableLayers[i].LayerName);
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

            // Check if optimal tiling supports depth-stencil attachment
            if ((props.OptimalTilingFeatures & FormatFeatureFlags.DepthStencilAttachmentBit) != 0)
            {
                return format;
            }
        }

        throw new Exception("[Vulkan] Failed to find a supported depth-stencil format!");
    }
}
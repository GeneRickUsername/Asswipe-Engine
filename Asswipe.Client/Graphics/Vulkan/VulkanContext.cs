using System.Runtime.InteropServices;
using Asswipe.Client.Engine;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.EXT;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Asswipe.Client.Graphics.Vulkan;

public unsafe class VulkanContext : EngineClass, IDisposable
{
    public WindowTarget PrimaryTarget { get; private set; } = null!;
    public Vk Vk { get; private set; }
    public Instance Instance { get; private set; }
    public KhrSurface khrSurface { get; private set; } = null!;
    public SurfaceKHR Surface { get; private set; }
    public PhysicalDevice PhysicalDevice { get; private set; }
    /// <summary>Pipelines may give each color attachment its own blend state / write mask.</summary>
    public bool IndependentBlendSupported { get; private set; }

    public Device Device { get; private set; }
    public Sampler LinearSampler { get; private set; }
    public Queue GraphicsQueue { get; private set; }
    public Queue PresentQueue { get; private set; }
    public uint GraphicsQueueFamilyIndex { get; private set; }
    public uint PresentQueueFamilyIndex { get; private set; }

    // Expose CommandPool, DescriptorPool, and shared PipelineCache
    public CommandPool CommandPool { get; private set; }
    public DescriptorPool DescriptorPool { get; private set; }
    public PipelineCache PipelineCache { get; private set; }
    private string? _pipelineCachePath;
    private int _pipelineCacheInitialSize;

    private readonly List<WindowTarget> _targets = new();
    public IReadOnlyList<WindowTarget> Targets => _targets;
    private ExtDebugUtils? _debugUtils;

    public VulkanContext(string appName, GameWindow window, uint width, uint height)
    {
        Vk = Vk.GetApi();
        InitializeVulkan(appName, window);

        // Setup primary window target with the given dimensions
        PrimaryTarget = new WindowTarget(this, width, height);
        _targets.Add(PrimaryTarget);
    }

    /// <summary>Launch option that has Vulkan's validation layer check everything the game asks of the graphics card.</summary>
    public const string ValidateOption = "--validate-vulkan";

    private unsafe void InitializeVulkan(string appName, GameWindow window)
    {
        // -------------------------------------------------------------
        // 1. Gather Extensions & Setup Instance Creation
        // -------------------------------------------------------------
        const string validationLayer = "VK_LAYER_KHRONOS_validation";
        // It looks at every command, which takes several times as long as recording them.
        bool wanted = Environment.GetCommandLineArgs().Contains(ValidateOption);
        bool enableValidation = wanted && CheckValidationLayerSupport(Vk, validationLayer);
        if (wanted) Console.WriteLine(enableValidation ? "[Vulkan] Validation is on." : $"[Vulkan] {ValidateOption} needs the Vulkan SDK, which wasn't found.");

        string[] layers = enableValidation ? [validationLayer] : [];

        // Ask GLFW which instance extensions it needs for this platform's surface (glfwGetRequiredInstanceExtensions)
        string[] extensions = window.GetRequiredInstanceExtensions()
            .Append(KhrSurface.ExtensionName)
            .Append(ExtDebugUtils.ExtensionName)
            .Distinct()
            .ToArray();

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

        var created = Vk.CreateInstance(&instanceInfo, null, out var instance);
        if (created != Result.Success)
        {
            SilkMarshal.Free((nint)pLayers);
            SilkMarshal.Free((nint)pExtensions);
            Marshal.FreeHGlobal(appNamePtr);
            Marshal.FreeHGlobal(engineNamePtr);
            throw new Exception($"[Vulkan Context] Failed to create Vulkan Instance ({created}; layers [{string.Join(", ", layers)}], extensions [{string.Join(", ", extensions)}]).");
        }
        Instance = instance;

        SilkMarshal.Free((nint)pLayers);
        SilkMarshal.Free((nint)pExtensions);
        Marshal.FreeHGlobal(appNamePtr);
        Marshal.FreeHGlobal(engineNamePtr);

        // -------------------------------------------------------------
        // 2. Register Debug Messenger & Create GLFW Window Surface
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

        // Create the presentation surface from the GLFW window (glfwCreateWindowSurface)
        Surface = window.CreateSurface(Instance);
        if (Surface.Handle == 0)
        {
            throw new Exception("[Vulkan Context] GLFW failed to create a Vulkan window surface.");
        }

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

        // Independent blend: the particle pipeline writes only the g-buffer albedo (per-attachment write masks).
        Vk.GetPhysicalDeviceFeatures(PhysicalDevice, out PhysicalDeviceFeatures supported);
        PhysicalDeviceFeatures deviceFeatures = new()
        {
            SamplerAnisotropy = true,
            IndependentBlend = supported.IndependentBlend,
        };
        IndependentBlendSupported = supported.IndependentBlend;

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

        DeviceCreateInfo deviceCreateInfo = new()
        {
            SType = StructureType.DeviceCreateInfo,
            PNext = &bufferDeviceAddressFeatures,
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

        InitPipelineCache();
    }

    private void InitPipelineCache()
    {
        Vk.GetPhysicalDeviceProperties(PhysicalDevice, out var props);
        // Mesa lavapipe (CPU software Vulkan) is unstable with shared on-disk VkPipelineCache binaries across parallel processes;
        // SPIR-V compilation is already cached on disk in RuntimeShaderCompiler.
        if (props.DeviceType == PhysicalDeviceType.Cpu) return;
        string? env = Environment.GetEnvironmentVariable("ASSWIPE_SHADER_CACHE");
        string dir = !string.IsNullOrWhiteSpace(env) ? env : Path.Combine(Path.GetTempPath(), "asswipe-shader-cache");
        try { Directory.CreateDirectory(dir); } catch { }
        _pipelineCachePath = Path.Combine(dir, $"vk-pipeline-cache-{props.VendorID:X4}-{props.DeviceID:X4}-{props.DriverVersion:X8}.bin");

        byte[] initialData = Array.Empty<byte>();
        try
        {
            if (File.Exists(_pipelineCachePath))
                initialData = File.ReadAllBytes(_pipelineCachePath);
        }
        catch { initialData = Array.Empty<byte>(); }
        _pipelineCacheInitialSize = initialData.Length;

        fixed (byte* pData = initialData)
        {
            PipelineCacheCreateInfo cacheInfo = new()
            {
                SType = StructureType.PipelineCacheCreateInfo,
                InitialDataSize = (nuint)initialData.Length,
                PInitialData = initialData.Length > 0 ? pData : null
            };
            if (Vk.CreatePipelineCache(Device, &cacheInfo, null, out var cache) == Result.Success)
                PipelineCache = cache;
        }
    }

    /// <summary>Persists compiled Vulkan pipeline binaries to disk so subsequent launches skip driver/LLVM JIT compilation.</summary>
    public void SavePipelineCache()
    {
        if (PipelineCache.Handle == 0 || string.IsNullOrEmpty(_pipelineCachePath)) return;
        try
        {
            nuint size = 0;
            if (Vk.GetPipelineCacheData(Device, PipelineCache, &size, null) != Result.Success || size == 0) return;
            // Avoid redundant disk writes if cache hasn't grown beyond what we loaded.
            if ((int)size <= _pipelineCacheInitialSize && File.Exists(_pipelineCachePath)) return;
            byte[] data = new byte[size];
            fixed (byte* pData = data)
            {
                if (Vk.GetPipelineCacheData(Device, PipelineCache, &size, pData) != Result.Success) return;
            }
            string tmp = $"{_pipelineCachePath}.{Environment.ProcessId}.tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, _pipelineCachePath, overwrite: true);
            _pipelineCacheInitialSize = data.Length;
        }
        catch { /* best-effort cache save */ }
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
            SavePipelineCache();
            if (PipelineCache.Handle != 0) Vk.DestroyPipelineCache(Device, PipelineCache, null);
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

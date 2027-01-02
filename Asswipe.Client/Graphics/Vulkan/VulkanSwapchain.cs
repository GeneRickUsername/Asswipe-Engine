using Asswipe.Client.Graphics.Vulkan;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Semaphore = Silk.NET.Vulkan.Semaphore;

public class VulkanSwapchain : IDisposable
{
    private readonly VulkanContext _context;
    private readonly KhrSwapchain _khrSwapchain;

    // Track dimensions manually instead of IWindow
    private uint _width;
    private uint _height;

    public SwapchainKHR Swapchain { get; private set; }
    public Format ImageFormat { get; private set; }
    public Extent2D Extent { get; private set; }
    public Image[] SwapchainImages { get; private set; } = Array.Empty<Image>();
    public ImageView[] SwapchainImageViews { get; private set; } = Array.Empty<ImageView>();

    public CommandPool CommandPool { get; private set; }
    public CommandBuffer[] CommandBuffers { get; private set; } = Array.Empty<CommandBuffer>();

    // Signal when swapchain finishes recreating (e.g., to recreate depth buffer)
    public event Action<Extent2D>? OnSwapchainResized;

    // Index by CurrentFrame (Frames-in-Flight)
    private Semaphore[] _imageAvailableSemaphores = Array.Empty<Semaphore>();
    private Fence[] _inFlightFences = Array.Empty<Fence>();
    private CommandBuffer _computeCommandBuffer;
    private Fence _computeFence;

    // Index by ImageIndex (Swapchain Images Count)
    private Semaphore[] _renderFinishedSemaphores = Array.Empty<Semaphore>();

    public uint CurrentFrame { get; private set; }
    public uint ImageIndex { get; private set; }
    public uint MaxFramesInFlight = 2;
    /// <summary>Dedicated staging slot reserved for non-blocking simulation-compute bypass submissions.</summary>
    public uint ComputeBypassSlot => MaxFramesInFlight;

    public bool IsSizeDirty { get; set; } = false;

    public VulkanSwapchain(VulkanContext context, uint width, uint height)
    {
        _context = context;
        _width = width;
        _height = height;

        if (!_context.Vk.TryGetDeviceExtension(_context.Instance, _context.Device, out _khrSwapchain))
        {
            throw new Exception("[VulkanSwapchain] Failed to load VK_KHR_swapchain extension.");
        }

        CreateSwapchain();
        CreateImageViews();
        CreateCommandPoolAndBuffers();
        CreateSyncObjects();
    }

    public void SetDimensions(uint width, uint height)
    {
        if (_width != width || _height != height)
        {
            _width = width;
            _height = height;
            IsSizeDirty = true;
        }
    }

    public void RecreateSwapchain()
    {
        if (_width == 0 || _height == 0)
            return;

        // Query surface capabilities BEFORE tearing down the live swapchain: during window minimize
        // or rapid Win32 drag-resize, capabilities.CurrentExtent can temporarily report 0x0.
        _context.khrSurface.GetPhysicalDeviceSurfaceCapabilities(_context.PhysicalDevice, _context.Surface, out var caps);
        uint targetW = caps.CurrentExtent.Width != uint.MaxValue
            ? caps.CurrentExtent.Width
            : Math.Clamp(_width, caps.MinImageExtent.Width, caps.MaxImageExtent.Width);
        uint targetH = caps.CurrentExtent.Height != uint.MaxValue
            ? caps.CurrentExtent.Height
            : Math.Clamp(_height, caps.MinImageExtent.Height, caps.MaxImageExtent.Height);
        if (targetW == 0 || targetH == 0)
        {
            IsSizeDirty = true;
            return;
        }

        unsafe
        {
            _context.Vk.DeviceWaitIdle(_context.Device);
        }

        SwapchainKHR oldSwapchain = Swapchain;

        unsafe
        {
            foreach (var view in SwapchainImageViews)
            {
                if (view.Handle != 0)
                    _context.Vk.DestroyImageView(_context.Device, view, null);
            }
        }

        CreateSwapchain(oldSwapchain);

        unsafe
        {
            if (oldSwapchain.Handle != 0 && oldSwapchain.Handle != Swapchain.Handle)
            {
                _khrSwapchain.DestroySwapchain(_context.Device, oldSwapchain, null);
            }
        }

        CreateImageViews();
        RecreateRenderFinishedSemaphores();

        IsSizeDirty = false;

        // Notify external renderers to resize depth buffer and framebuffer targets
        OnSwapchainResized?.Invoke(Extent);
    }

    private unsafe void CleanupSwapchainOnly()
    {
        foreach (var view in SwapchainImageViews)
        {
            if (view.Handle != 0)
                _context.Vk.DestroyImageView(_context.Device, view, null);
        }

        if (Swapchain.Handle != 0)
        {
            _khrSwapchain.DestroySwapchain(_context.Device, Swapchain, null);
        }
    }

    private unsafe void CreateSwapchain(SwapchainKHR oldSwapchain = default)
    {
        _context.khrSurface.GetPhysicalDeviceSurfaceCapabilities(_context.PhysicalDevice, _context.Surface, out var capabilities);

        uint formatCount = 0;
        _context.khrSurface.GetPhysicalDeviceSurfaceFormats(_context.PhysicalDevice, _context.Surface, &formatCount, null);
        SurfaceFormatKHR* formats = stackalloc SurfaceFormatKHR[(int)formatCount];
        _context.khrSurface.GetPhysicalDeviceSurfaceFormats(_context.PhysicalDevice, _context.Surface, &formatCount, formats);

        SurfaceFormatKHR surfaceFormat = formats[0];
        for (int i = 0; i < formatCount; i++)
        {
            if (formats[i].Format == Format.B8G8R8A8Srgb && formats[i].ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
            {
                surfaceFormat = formats[i];
                break;
            }
        }

        ImageFormat = surfaceFormat.Format;

        uint width = capabilities.CurrentExtent.Width != uint.MaxValue
            ? capabilities.CurrentExtent.Width
            : Math.Clamp(_width, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width);
        uint height = capabilities.CurrentExtent.Height != uint.MaxValue
            ? capabilities.CurrentExtent.Height
            : Math.Clamp(_height, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height);

        if (width == 0 || height == 0) return;

        Extent = new Extent2D { Width = width, Height = height };

        uint imageCount = capabilities.MinImageCount + 1;
        if (capabilities.MaxImageCount > 0 && imageCount > capabilities.MaxImageCount)
            imageCount = capabilities.MaxImageCount;

        uint modeCount = 0;
        _context.khrSurface.GetPhysicalDeviceSurfacePresentModes(_context.PhysicalDevice, _context.Surface, &modeCount, null);
        PresentModeKHR presentMode = PresentModeKHR.FifoKhr;
        if (modeCount > 0)
        {
            PresentModeKHR* modes = stackalloc PresentModeKHR[(int)modeCount];
            _context.khrSurface.GetPhysicalDeviceSurfacePresentModes(_context.PhysicalDevice, _context.Surface, &modeCount, modes);
            // Prefer tear-free low-latency MailboxKhr (avoids 30 FPS half-refresh VSync stalls); fall back to FifoKhr.
            for (int i = 0; i < modeCount; i++)
            {
                if (modes[i] == PresentModeKHR.MailboxKhr)
                {
                    presentMode = PresentModeKHR.MailboxKhr;
                    break;
                }
            }
        }

        SwapchainCreateInfoKHR createInfo = new SwapchainCreateInfoKHR
        {
            SType = StructureType.SwapchainCreateInfoKhr,
            Surface = _context.Surface,
            MinImageCount = imageCount,
            ImageFormat = surfaceFormat.Format,
            ImageColorSpace = surfaceFormat.ColorSpace,
            ImageExtent = Extent,
            ImageArrayLayers = 1,
            ImageUsage = ImageUsageFlags.ColorAttachmentBit
                | (capabilities.SupportedUsageFlags.HasFlag(ImageUsageFlags.TransferSrcBit) ? ImageUsageFlags.TransferSrcBit : 0),
            ImageSharingMode = SharingMode.Exclusive,
            PreTransform = capabilities.CurrentTransform,
            CompositeAlpha = CompositeAlphaFlagsKHR.OpaqueBitKhr,
            PresentMode = presentMode,
            Clipped = true,
            OldSwapchain = oldSwapchain
        };

        if (!_context.Vk.TryGetDeviceExtension(_context.Instance, _context.Device, out KhrSwapchain khrSwapchain))
        {
            throw new Exception("[VulkanSwapchain] Failed to reload VK_KHR_swapchain extension.");
        }

        if (khrSwapchain.CreateSwapchain(_context.Device, &createInfo, null, out var swapchain) != Result.Success)
        {
            throw new Exception("[VulkanSwapchain] Failed to create Swapchain.");
        }

        Swapchain = swapchain;

        khrSwapchain.GetSwapchainImages(_context.Device, Swapchain, &imageCount, null);
        SwapchainImages = new Image[imageCount];
        fixed (Image* imagesPtr = SwapchainImages)
        {
            khrSwapchain.GetSwapchainImages(_context.Device, Swapchain, &imageCount, imagesPtr);
        }
    }

    private unsafe void CreateImageViews()
    {
        SwapchainImageViews = new ImageView[SwapchainImages.Length];

        for (int i = 0; i < SwapchainImages.Length; i++)
        {
            ImageViewCreateInfo createInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = SwapchainImages[i],
                ViewType = ImageViewType.Type2D,
                Format = ImageFormat,
                Components = new ComponentMapping
                {
                    R = ComponentSwizzle.Identity,
                    G = ComponentSwizzle.Identity,
                    B = ComponentSwizzle.Identity,
                    A = ComponentSwizzle.Identity
                },
                SubresourceRange = new ImageSubresourceRange
                {
                    AspectMask = ImageAspectFlags.ColorBit,
                    BaseMipLevel = 0,
                    LevelCount = 1,
                    BaseArrayLayer = 0,
                    LayerCount = 1
                }
            };

            if (_context.Vk.CreateImageView(_context.Device, &createInfo, null, out SwapchainImageViews[i]) != Result.Success)
            {
                throw new Exception($"[VulkanSwapchain] Failed to create ImageView for index {i}.");
            }
        }
    }

    private unsafe void CreateCommandPoolAndBuffers()
    {
        CommandPoolCreateInfo poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _context.GraphicsQueueFamilyIndex
        };

        if (_context.Vk.CreateCommandPool(_context.Device, &poolInfo, null, out var pool) != Result.Success)
        {
            throw new Exception("[VulkanSwapchain] Failed to create Command Pool.");
        }
        CommandPool = pool;

        CommandBufferAllocateInfo allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = CommandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = MaxFramesInFlight
        };

        CommandBuffers = new CommandBuffer[MaxFramesInFlight];
        fixed (CommandBuffer* cbPtr = CommandBuffers)
        {
            if (_context.Vk.AllocateCommandBuffers(_context.Device, &allocInfo, cbPtr) != Result.Success)
            {
                throw new Exception("[VulkanSwapchain] Failed to allocate Command Buffers.");
            }
        }

        CommandBufferAllocateInfo computeAlloc = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = CommandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1
        };
        CommandBuffer computeCb = default;
        if (_context.Vk.AllocateCommandBuffers(_context.Device, &computeAlloc, &computeCb) != Result.Success)
        {
            throw new Exception("[VulkanSwapchain] Failed to allocate Compute Bypass Command Buffer.");
        }
        _computeCommandBuffer = computeCb;
    }

    private unsafe void CreateSyncObjects()
    {
        _imageAvailableSemaphores = new Semaphore[MaxFramesInFlight];
        _inFlightFences = new Fence[MaxFramesInFlight];

        SemaphoreCreateInfo semaphoreInfo = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        FenceCreateInfo fenceInfo = new FenceCreateInfo
        {
            SType = StructureType.FenceCreateInfo,
            Flags = FenceCreateFlags.SignaledBit
        };

        for (int i = 0; i < MaxFramesInFlight; i++)
        {
            if (_context.Vk.CreateSemaphore(_context.Device, &semaphoreInfo, null, out _imageAvailableSemaphores[i]) != Result.Success ||
                _context.Vk.CreateFence(_context.Device, &fenceInfo, null, out _inFlightFences[i]) != Result.Success)
            {
                throw new Exception("[VulkanSwapchain] Failed to create frame sync objects.");
            }
        }

        if (_context.Vk.CreateFence(_context.Device, &fenceInfo, null, out _computeFence) != Result.Success)
        {
            throw new Exception("[VulkanSwapchain] Failed to create compute bypass fence.");
        }

        RecreateRenderFinishedSemaphores();
    }

    private unsafe void RecreateRenderFinishedSemaphores()
    {
        foreach (var sem in _renderFinishedSemaphores)
        {
            if (sem.Handle != 0)
                _context.Vk.DestroySemaphore(_context.Device, sem, null);
        }

        _renderFinishedSemaphores = new Semaphore[SwapchainImages.Length];
        SemaphoreCreateInfo semaphoreInfo = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };

        for (int i = 0; i < SwapchainImages.Length; i++)
        {
            if (_context.Vk.CreateSemaphore(_context.Device, &semaphoreInfo, null, out _renderFinishedSemaphores[i]) != Result.Success)
            {
                throw new Exception("[VulkanSwapchain] Failed to create render finished semaphore.");
            }
        }
    }

    public unsafe bool BeginFrame(out CommandBuffer cmd, bool waitIfBusy = true)
    {
        cmd = default;

        if (IsSizeDirty)
        {
            RecreateSwapchain();
            return false;
        }

        Fence fence = _inFlightFences[CurrentFrame];
        if (!waitIfBusy)
        {
            // Non-blocking GPU readiness probe: skip heavy graphics rendering while GPU is busy so CPU logic never stalls.
            if (_context.Vk.GetFenceStatus(_context.Device, fence) == Result.NotReady)
                return false;
        }
        else
        {
            _context.Vk.WaitForFences(_context.Device, 1, &fence, true, ulong.MaxValue);
        }

        uint imgIndex = 0;
        Result result = _khrSwapchain.AcquireNextImage(
            _context.Device,
            Swapchain,
            waitIfBusy ? ulong.MaxValue : 0UL,
            _imageAvailableSemaphores[CurrentFrame],
            default,
            &imgIndex);

        if (!waitIfBusy && (result == Result.NotReady || result == Result.Timeout))
            return false;

        if (result == Result.ErrorOutOfDateKhr)
        {
            RecreateSwapchain();
            return false;
        }
        else if (result != Result.Success && result != Result.SuboptimalKhr)
        {
            throw new Exception("[VulkanSwapchain] Failed to acquire next image.");
        }

        ImageIndex = imgIndex;
        _context.Vk.ResetFences(_context.Device, 1, &fence);

        cmd = CommandBuffers[CurrentFrame];
        _context.Vk.ResetCommandBuffer(cmd, 0);

        CommandBufferBeginInfo beginInfo = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };

        _context.Vk.BeginCommandBuffer(cmd, &beginInfo);
        return true;
    }

    /// <summary>
    /// Non-blocking compute-only command buffer acquisition used when graphics rendering is bypassed because the GPU is busy.
    /// Allows simulation compute passes (water/wind/surface interaction) to keep stepping without blocking the CPU.
    /// </summary>
    public unsafe bool TryBeginComputeBypass(out CommandBuffer cmd)
    {
        cmd = default;
        if (_computeFence.Handle == 0 || _computeCommandBuffer.Handle == 0) return false;
        if (_context.Vk.GetFenceStatus(_context.Device, _computeFence) == Result.NotReady) return false;

        Fence f = _computeFence;
        _context.Vk.ResetFences(_context.Device, 1, &f);
        cmd = _computeCommandBuffer;
        _context.Vk.ResetCommandBuffer(cmd, 0);
        CommandBufferBeginInfo beginInfo = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };
        _context.Vk.BeginCommandBuffer(cmd, &beginInfo);
        return true;
    }

    /// <summary>Submits the simulation-compute-only bypass command buffer to the graphics/compute queue (no present).</summary>
    public unsafe void EndComputeBypass(CommandBuffer cmd)
    {
        _context.Vk.EndCommandBuffer(cmd);
        SubmitInfo submitInfo = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &cmd
        };
        _context.Vk.QueueSubmit(_context.GraphicsQueue, 1, &submitInfo, _computeFence);
    }

    public unsafe void EndFrame(CommandBuffer cmd)
    {
        _context.Vk.EndCommandBuffer(cmd);

        Semaphore waitSemaphore = _imageAvailableSemaphores[CurrentFrame];
        Semaphore signalSemaphore = _renderFinishedSemaphores[ImageIndex];
        PipelineStageFlags waitStage = PipelineStageFlags.ColorAttachmentOutputBit;

        SubmitInfo submitInfo = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &waitSemaphore,
            PWaitDstStageMask = &waitStage,
            CommandBufferCount = 1,
            PCommandBuffers = &cmd,
            SignalSemaphoreCount = 1,
            PSignalSemaphores = &signalSemaphore
        };

        Fence fence = _inFlightFences[CurrentFrame];
        _context.Vk.QueueSubmit(_context.GraphicsQueue, 1, &submitInfo, fence);

        SwapchainKHR swapchain = Swapchain;
        uint imgIndex = ImageIndex;

        PresentInfoKHR presentInfo = new PresentInfoKHR
        {
            SType = StructureType.PresentInfoKhr,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &signalSemaphore,
            SwapchainCount = 1,
            PSwapchains = &swapchain,
            PImageIndices = &imgIndex
        };

        Result result = _khrSwapchain.QueuePresent(_context.PresentQueue, &presentInfo);

        if (result == Result.ErrorOutOfDateKhr || result == Result.SuboptimalKhr || IsSizeDirty)
        {
            IsSizeDirty = false;
            RecreateSwapchain();
        }
        else if (result != Result.Success)
        {
            throw new Exception("[VulkanSwapchain] Failed to present swapchain image.");
        }

        CurrentFrame = (CurrentFrame + 1) % MaxFramesInFlight;
    }

    public unsafe void Dispose()
    {
        for (int i = 0; i < MaxFramesInFlight; i++)
        {
            _context.Vk.DestroySemaphore(_context.Device, _imageAvailableSemaphores[i], null);
            _context.Vk.DestroyFence(_context.Device, _inFlightFences[i], null);
        }

        if (_computeFence.Handle != 0)
            _context.Vk.DestroyFence(_context.Device, _computeFence, null);

        foreach (var sem in _renderFinishedSemaphores)
        {
            if (sem.Handle != 0)
                _context.Vk.DestroySemaphore(_context.Device, sem, null);
        }

        if (CommandPool.Handle != 0)
        {
            _context.Vk.DestroyCommandPool(_context.Device, CommandPool, null);
        }

        CleanupSwapchainOnly();

        _khrSwapchain.Dispose();
    }
}
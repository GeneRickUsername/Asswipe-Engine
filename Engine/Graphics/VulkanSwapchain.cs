using Asswipe.Engine.Graphics;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Windowing;
using Semaphore = Silk.NET.Vulkan.Semaphore;

public class VulkanSwapchain : IDisposable
{
    private readonly VulkanContext _context;
    private readonly KhrSwapchain _khrSwapchain;
    private readonly IWindow _window;

    public SwapchainKHR Swapchain { get; private set; }
    public Format ImageFormat { get; private set; }
    public Extent2D Extent { get; private set; }
    public Image[] SwapchainImages { get; private set; } = Array.Empty<Image>();
    public ImageView[] SwapchainImageViews { get; private set; } = Array.Empty<ImageView>();

    public CommandPool CommandPool { get; private set; }
    public CommandBuffer[] CommandBuffers { get; private set; } = Array.Empty<CommandBuffer>();

    private Semaphore[] _imageAvailableSemaphores = Array.Empty<Semaphore>();
    private Semaphore[] _renderFinishedSemaphores = Array.Empty<Semaphore>();
    private Fence[] _inFlightFences = Array.Empty<Fence>();

    public uint CurrentFrame { get; private set; }
    public uint ImageIndex { get; private set; }
    public const int MaxFramesInFlight = 2;

    public bool IsSizeDirty { get; set; } = false;

    public VulkanSwapchain(VulkanContext context, IWindow window)
    {
        _context = context;
        _window = window;

        if (!_context.Vk.TryGetDeviceExtension(_context.Instance, _context.Device, out _khrSwapchain))
        {
            throw new Exception("[VulkanSwapchain] Failed to load VK_KHR_swapchain extension.");
        }

        CreateSwapchain();
        CreateImageViews();
        CreateCommandPoolAndBuffers();
        CreateSyncObjects();
    }

    public void RecreateSwapchain()
    {
        // 1. Guard against 0x0 window dimensions (Minimization or active dragging)
        if (_window.FramebufferSize.X <= 0 || _window.FramebufferSize.Y <= 0)
            return;

        unsafe
        {
            // 2. Wait for graphics queue to finish executing existing command buffers
            _context.Vk.DeviceWaitIdle(_context.Device);
        }

        // 3. Store old swapchain handle BEFORE cleanup
        SwapchainKHR oldSwapchain = Swapchain;

        // 4. Destroy ImageViews ONLY (DO NOT destroy OldSwapchain yet!)
        unsafe
        {
            foreach (var view in SwapchainImageViews)
            {
                if (view.Handle != 0)
                    _context.Vk.DestroyImageView(_context.Device, view, null);
            }
        }

        // 5. Create new Swapchain passing oldSwapchain
        CreateSwapchain(oldSwapchain);

        // 6. NOW safely destroy the old swapchain
        unsafe
        {
            if (oldSwapchain.Handle != 0)
            {
                _khrSwapchain.DestroySwapchain(_context.Device, oldSwapchain, null);
            }
        }

        // 7. Recreate ImageViews for the new swapchain images
        CreateImageViews();

        IsSizeDirty = false;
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

        // Guard against 0 dimensions
        uint width = Math.Clamp((uint)_window.FramebufferSize.X, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width);
        uint height = Math.Clamp((uint)_window.FramebufferSize.Y, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height);

        if (width == 0 || height == 0) return;

        Extent = new Extent2D { Width = width, Height = height };

        uint imageCount = capabilities.MinImageCount + 1;
        if (capabilities.MaxImageCount > 0 && imageCount > capabilities.MaxImageCount)
        {
            imageCount = capabilities.MaxImageCount;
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
            ImageUsage = ImageUsageFlags.ColorAttachmentBit,
            ImageSharingMode = SharingMode.Exclusive,
            PreTransform = capabilities.CurrentTransform,
            CompositeAlpha = CompositeAlphaFlagsKHR.OpaqueBitKhr,
            PresentMode = PresentModeKHR.FifoKhr,
            Clipped = true,
            OldSwapchain = oldSwapchain // Pass valid old handle
        };

        // Reload extension handle if VTable was invalidated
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
    }

    private unsafe void CreateSyncObjects()
    {
        _imageAvailableSemaphores = new Semaphore[MaxFramesInFlight];
        _renderFinishedSemaphores = new Semaphore[MaxFramesInFlight];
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
                _context.Vk.CreateSemaphore(_context.Device, &semaphoreInfo, null, out _renderFinishedSemaphores[i]) != Result.Success ||
                _context.Vk.CreateFence(_context.Device, &fenceInfo, null, out _inFlightFences[i]) != Result.Success)
            {
                throw new Exception("[VulkanSwapchain] Failed to create sync objects.");
            }
        }
    }

    public unsafe bool BeginFrame(out CommandBuffer cmd)
    {
        cmd = default;

        if (IsSizeDirty)
        {
            RecreateSwapchain();
            return false;
        }

        Fence fence = _inFlightFences[CurrentFrame];
        _context.Vk.WaitForFences(_context.Device, 1, &fence, true, ulong.MaxValue);

        uint imgIndex = 0;
        Result result = _khrSwapchain.AcquireNextImage(
            _context.Device,
            Swapchain,
            ulong.MaxValue,
            _imageAvailableSemaphores[CurrentFrame],
            default,
            &imgIndex);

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

    public unsafe void EndFrame(CommandBuffer cmd)
    {
        _context.Vk.EndCommandBuffer(cmd);

        Semaphore waitSemaphore = _imageAvailableSemaphores[CurrentFrame];
        Semaphore signalSemaphore = _renderFinishedSemaphores[CurrentFrame];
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
            _context.Vk.DestroySemaphore(_context.Device, _renderFinishedSemaphores[i], null);
            _context.Vk.DestroyFence(_context.Device, _inFlightFences[i], null);
        }

        if (CommandPool.Handle != 0)
        {
            _context.Vk.DestroyCommandPool(_context.Device, CommandPool, null);
        }

        CleanupSwapchainOnly();

        _khrSwapchain.Dispose();
    }
}
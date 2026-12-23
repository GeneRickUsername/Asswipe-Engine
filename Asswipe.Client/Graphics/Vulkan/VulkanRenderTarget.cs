using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

public unsafe class VulkanRenderTarget : IDisposable
{
    protected readonly Vk Vk;
    protected readonly Device Device;

    public Image Image { get; protected set; }
    public DeviceMemory Memory { get; protected set; }
    public ImageView ImageView { get; protected set; }
    public Format Format { get; protected set; }
    public Extent2D Extent { get; protected set; }
    public uint Width => Extent.Width;
    public uint Height => Extent.Height;

    /// <summary>
    /// Constructs a general-purpose color render target (e.g., G-Buffer RTs or Offscreen Color Buffers)
    /// defaulted with ColorAttachmentBit and SampledBit usage.
    /// </summary>
    public VulkanRenderTarget(Vk vk, Device device, PhysicalDevice physicalDevice, Extent2D extent, Format format)
        : this(
            vk,
            device,
            physicalDevice,
            extent,
            format,
            ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit,
            ImageAspectFlags.ColorBit)
    {
    }

    /// <summary>
    /// Base constructor allowing flexible usage and aspect flag configurations.
    /// </summary>
    protected VulkanRenderTarget(
        Vk vk,
        Device device,
        PhysicalDevice physicalDevice,
        Extent2D extent,
        Format format,
        ImageUsageFlags usage,
        ImageAspectFlags aspectMask)
    {
        Vk = vk;
        Device = device;
        Format = format;
        Extent = extent;

        // 1. Create Image
        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(extent.Width, extent.Height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Format = Format,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = usage,
            Samples = SampleCountFlags.Count1Bit,
            SharingMode = SharingMode.Exclusive
        };

        if (Vk.CreateImage(Device, &imageInfo, null, out var image) != Result.Success)
            throw new Exception($"[{GetType().Name}] Failed to create Vulkan image!");
        Image = image;

        // 2. Allocate Device-Local GPU Memory
        Vk.GetImageMemoryRequirements(Device, Image, out var memReqs);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = FindMemoryType(physicalDevice, memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        if (Vk.AllocateMemory(Device, &allocInfo, null, out var memory) != Result.Success)
            throw new Exception($"[{GetType().Name}] Failed to allocate GPU memory!");
        Memory = memory;

        Vk.BindImageMemory(Device, Image, Memory, 0);

        // 3. Create ImageView
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = Image,
            ViewType = ImageViewType.Type2D,
            Format = Format,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = aspectMask,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 1
            }
        };

        if (Vk.CreateImageView(Device, &viewInfo, null, out var imageView) != Result.Success)
            throw new Exception($"[{GetType().Name}] Failed to create image view!");
        ImageView = imageView;
    }

    protected uint FindMemoryType(PhysicalDevice physicalDevice, uint typeFilter, MemoryPropertyFlags properties)
    {
        Vk.GetPhysicalDeviceMemoryProperties(physicalDevice, out PhysicalDeviceMemoryProperties memProperties);

        for (int i = 0; i < memProperties.MemoryTypeCount; i++)
        {
            if ((typeFilter & (1u << i)) != 0 &&
                (memProperties.MemoryTypes[i].PropertyFlags & properties) == properties)
            {
                return (uint)i;
            }
        }

        throw new Exception($"[{GetType().Name}] Failed to find suitable GPU memory type!");
    }

    public virtual void Dispose()
    {
        if (ImageView.Handle != 0) Vk.DestroyImageView(Device, ImageView, null);
        if (Image.Handle != 0) Vk.DestroyImage(Device, Image, null);
        if (Memory.Handle != 0) Vk.FreeMemory(Device, Memory, null);
    }
}

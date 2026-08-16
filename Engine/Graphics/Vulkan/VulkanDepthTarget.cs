using System;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics.Vulkan;

public unsafe class VulkanDepthTarget : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;

    public Image Image { get; private set; }
    public DeviceMemory Memory { get; private set; }
    public ImageView ImageView { get; private set; }
    public Format DepthFormat { get; private set; }

    public VulkanDepthTarget(Vk vk, Device device, PhysicalDevice physicalDevice, Extent2D extent, Format depthFormat)
    {
        _vk = vk;
        _device = device;
        DepthFormat = depthFormat;

        // 1. Create Depth Image
        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(extent.Width, extent.Height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Format = DepthFormat,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.DepthStencilAttachmentBit,
            Samples = SampleCountFlags.Count1Bit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out var image) != Result.Success)
            throw new Exception("[VulkanDepthTarget] Failed to create depth image!");
        Image = image;

        // 2. Allocate GPU Device-Local Memory
        _vk.GetImageMemoryRequirements(_device, Image, out var memReqs);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = FindMemoryType(physicalDevice, memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out var memory) != Result.Success)
            throw new Exception("[VulkanDepthTarget] Failed to allocate depth memory!");
        Memory = memory;

        _vk.BindImageMemory(_device, Image, Memory, 0);

        // 3. Create ImageView
        // Note: For rendering attachments, aspect mask MUST be DepthBit only.
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = Image,
            ViewType = ImageViewType.Type2D,
            Format = DepthFormat,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = ImageAspectFlags.DepthBit,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 1
            }
        };

        if (_vk.CreateImageView(_device, &viewInfo, null, out var imageView) != Result.Success)
            throw new Exception("[VulkanDepthTarget] Failed to create depth image view!");
        ImageView = imageView;
    }

    private uint FindMemoryType(PhysicalDevice physicalDevice, uint typeFilter, MemoryPropertyFlags properties)
    {
        _vk.GetPhysicalDeviceMemoryProperties(physicalDevice, out PhysicalDeviceMemoryProperties memProperties);

        for (int i = 0; i < memProperties.MemoryTypeCount; i++)
        {
            if ((typeFilter & 1u << i) != 0 &&
                (memProperties.MemoryTypes[i].PropertyFlags & properties) == properties)
            {
                return (uint)i;
            }
        }

        throw new Exception("[VulkanDepthTarget] Failed to find suitable memory type!");
    }

    public void Dispose()
    {
        if (ImageView.Handle != 0) _vk.DestroyImageView(_device, ImageView, null);
        if (Image.Handle != 0) _vk.DestroyImage(_device, Image, null);
        if (Memory.Handle != 0) _vk.FreeMemory(_device, Memory, null);
    }
}
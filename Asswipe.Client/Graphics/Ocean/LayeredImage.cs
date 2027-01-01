using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Ocean;

/// <summary>A picture of several layers, or the six sides of a cube, that shaders sample and that compute shaders or copies fill.</summary>
public sealed unsafe class LayeredImage : IDisposable
{
    private readonly VulkanContext _vulkan;
    private readonly DeviceMemory _memory;

    public Image Image { get; }
    /// <summary>All of it, and only its finest level to write to.</summary>
    public ImageView View { get; }
    public ImageView Finest { get; }
    public uint Size { get; }
    public uint Layers { get; }
    public uint Levels { get; }

    public LayeredImage(VulkanContext vulkan, uint size, uint layers, uint levels, Format format, ImageUsageFlags usage, bool cube = false)
    {
        (_vulkan, Size, Layers, Levels) = (vulkan, size, layers, levels);
        var (vk, device) = (vulkan.Vk, vulkan.Device);
        ImageCreateInfo info = new()
        {
            SType = StructureType.ImageCreateInfo, ImageType = ImageType.Type2D, Extent = new Extent3D(size, size, 1), MipLevels = levels, ArrayLayers = layers, Format = format,
            Tiling = ImageTiling.Optimal, Usage = usage | ImageUsageFlags.SampledBit, Samples = SampleCountFlags.Count1Bit, Flags = cube ? ImageCreateFlags.CreateCubeCompatibleBit : 0
        };
        if (vk.CreateImage(device, &info, null, out var image) != Result.Success) throw new Exception("[LayeredImage] Failed to create the image.");
        Image = image;
        vk.GetImageMemoryRequirements(device, image, out var needs);
        vk.GetPhysicalDeviceMemoryProperties(vulkan.PhysicalDevice, out PhysicalDeviceMemoryProperties memory);
        uint type = 0;
        while (type < memory.MemoryTypeCount && ((needs.MemoryTypeBits & 1u << (int)type) == 0 || !memory.MemoryTypes[(int)type].PropertyFlags.HasFlag(MemoryPropertyFlags.DeviceLocalBit))) type++;
        MemoryAllocateInfo alloc = new() { SType = StructureType.MemoryAllocateInfo, AllocationSize = needs.Size, MemoryTypeIndex = type };
        if (vk.AllocateMemory(device, &alloc, null, out _memory) != Result.Success) throw new Exception("[LayeredImage] Failed to allocate the memory.");
        vk.BindImageMemory(device, image, _memory, 0);
        View = ViewOf(cube ? ImageViewType.TypeCube : ImageViewType.Type2DArray, levels);
        Finest = ViewOf(ImageViewType.Type2DArray, 1);

        ImageView ViewOf(ImageViewType kind, uint count)
        {
            ImageViewCreateInfo view = new() { SType = StructureType.ImageViewCreateInfo, Image = image, ViewType = kind, Format = format, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, count, 0, layers) };
            if (vk.CreateImageView(device, &view, null, out var made) != Result.Success) throw new Exception("[LayeredImage] Failed to create a view.");
            return made;
        }
    }

    /// <summary>A cube with one level, filled from memory: the points of each side in turn, as many halves for each as the format has.</summary>
    public static LayeredImage Cube(VulkanContext vulkan, VulkanBufferManager buffers, uint size, Format format, Half[] points)
    {
        var image = new LayeredImage(vulkan, size, 6, 1, format, ImageUsageFlags.TransferDstBit, true);
        using var staging = buffers.CreateBuffer((ulong)points.Length * 2, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        MemoryMarshal.AsBytes(points.AsSpan()).CopyTo(staging.GetMappedSpan<byte>());
        var cmd = buffers.BeginSingleTimeCommands();
        image.Move(cmd, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
        BufferImageCopy copy = new() { ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 6), ImageExtent = new Extent3D(size, size, 1) };
        vulkan.Vk.CmdCopyBufferToImage(cmd, staging.Handle, image.Image, ImageLayout.TransferDstOptimal, 1, &copy);
        image.Move(cmd, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
        buffers.EndSingleTimeCommands(cmd);
        return image;
    }

    /// <summary>Transitions mip levels with tight stage/access masks instead of global ALL_COMMANDS GPU drains.</summary>
    public void Move(CommandBuffer cmd, ImageLayout from, ImageLayout to, uint level = 0, uint count = Vk.RemainingMipLevels)
    {
        static (PipelineStageFlags Stage, AccessFlags Access) MaskFor(ImageLayout layout, bool isSrc) => layout switch
        {
            ImageLayout.Undefined             => (PipelineStageFlags.VertexShaderBit | PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit),
            ImageLayout.General               => (PipelineStageFlags.ComputeShaderBit, isSrc ? AccessFlags.ShaderWriteBit : AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit),
            ImageLayout.TransferSrcOptimal    => (PipelineStageFlags.TransferBit, AccessFlags.TransferReadBit),
            ImageLayout.TransferDstOptimal    => (PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit),
            ImageLayout.ShaderReadOnlyOptimal => (PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit),
            _                                 => (PipelineStageFlags.AllCommandsBit, AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit)
        };
        var (srcStage, srcAccess) = MaskFor(from, isSrc: true);
        var (dstStage, dstAccess) = MaskFor(to, isSrc: false);
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier, SrcAccessMask = srcAccess, DstAccessMask = dstAccess, OldLayout = from, NewLayout = to, SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored, Image = Image, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, level, count, 0, Layers)
        };
        _vulkan.Vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
    }

    /// <summary>Makes the coarser levels from the finest, which is in the General layout, and leaves all ready to be sampled.</summary>
    public void Shrink(CommandBuffer cmd)
    {
        Move(cmd, ImageLayout.General, ImageLayout.TransferSrcOptimal, 0, 1);
        if (Levels > 1) Move(cmd, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 1, Levels - 1);
        for (uint level = 1; level < Levels; level++)
        {
            ImageBlit blit = new() { SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level - 1, 0, Layers), DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level, 0, Layers) };
            blit.SrcOffsets[1] = new Offset3D((int)(Size >> (int)(level - 1)), (int)(Size >> (int)(level - 1)), 1);
            blit.DstOffsets[1] = new Offset3D((int)(Size >> (int)level), (int)(Size >> (int)level), 1);
            _vulkan.Vk.CmdBlitImage(cmd, Image, ImageLayout.TransferSrcOptimal, Image, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);
            Move(cmd, ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal, level, 1);
        }
        Move(cmd, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal);
    }

    public void Dispose()
    {
        var (vk, device) = (_vulkan.Vk, _vulkan.Device);
        vk.DestroyImageView(device, View, null);
        vk.DestroyImageView(device, Finest, null);
        vk.DestroyImage(device, Image, null);
        vk.FreeMemory(device, _memory, null);
    }
}

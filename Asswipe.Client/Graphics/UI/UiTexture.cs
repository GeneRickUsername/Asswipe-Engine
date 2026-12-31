using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.UI;

/// <summary>
/// RGBA8 sampled image used by the widget renderer (FontStashSharp glyph atlases, the 1x1 white texture).
///
/// Writes go to a CPU shadow copy; <see cref="RecordUpload"/> copies dirty texels to the GPU inside the
/// frame command buffer before the UI pass begins, so FontStashSharp can rasterize glyphs at any time
/// without stalling or touching the GPU mid-pass. One staging buffer per frame in flight avoids
/// overwriting data an earlier frame is still copying.
/// </summary>
public sealed unsafe class UiTexture : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;

    public int Width { get; }
    public int Height { get; }

    public Image Image { get; }
    public DeviceMemory Memory { get; }
    public ImageView View { get; }
    public DescriptorSet DescriptorSet { get; }

    private readonly byte[] _shadow;
    private readonly VulkanBuffer[] _staging;
    private int _dirtyMinX = int.MaxValue, _dirtyMinY = int.MaxValue, _dirtyMaxX, _dirtyMaxY;
    private bool _disposed;

    public bool IsDirty => _dirtyMinX <= _dirtyMaxX && _dirtyMinY <= _dirtyMaxY;

    public UiTexture(VulkanContext vulkan, VulkanBufferManager buffers, DescriptorSetLayout layout, Sampler sampler,
                     int width, int height, uint framesInFlight, ReadOnlySpan<byte> initialRgba = default)
    {
        _vk = vulkan.Vk;
        _device = vulkan.Device;
        Width = width;
        Height = height;
        _shadow = new byte[width * height * 4];

        if (!initialRgba.IsEmpty)
            initialRgba.CopyTo(_shadow);

        // 1. Device-local RGBA8 image
        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.R8G8B8A8Unorm,
            Extent = new Extent3D((uint)width, (uint)height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out var image) != Result.Success)
            throw new Exception($"[UiTexture] Failed to create {width}x{height} image.");
        Image = image;

        _vk.GetImageMemoryRequirements(_device, Image, out var memReqs);
        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = buffers.FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out var memory) != Result.Success)
            throw new Exception("[UiTexture] Failed to allocate image memory.");
        Memory = memory;
        _vk.BindImageMemory(_device, Image, Memory, 0);

        // 2. Per-frame staging buffers (persistently mapped)
        ulong byteSize = (ulong)_shadow.Length;
        _staging = new VulkanBuffer[Math.Max(1u, framesInFlight)];
        for (int i = 0; i < _staging.Length; i++)
            _staging[i] = buffers.CreateBuffer(byteSize, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        // 3. Initial contents: Undefined -> TransferDst -> ShaderReadOnly via a one-off submit
        Marshal.Copy(_shadow, 0, (nint)_staging[0].MappedPtr, _shadow.Length);
        buffers.CopyBufferToImage(_staging[0].Handle, Image, (uint)width, (uint)height);

        // 4. View + descriptor set
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = Image,
            ViewType = ImageViewType.Type2D,
            Format = Format.R8G8B8A8Unorm,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        if (_vk.CreateImageView(_device, &viewInfo, null, out var view) != Result.Success)
            throw new Exception("[UiTexture] Failed to create image view.");
        View = view;

        DescriptorSetAllocateInfo setAlloc = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = vulkan.DescriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        if (_vk.AllocateDescriptorSets(_device, &setAlloc, out var set) != Result.Success)
            throw new Exception("[UiTexture] Failed to allocate descriptor set.");
        DescriptorSet = set;

        DescriptorImageInfo imageDesc = new()
        {
            Sampler = sampler,
            ImageView = View,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = DescriptorSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageDesc
        };

        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
        _descriptorPool = vulkan.DescriptorPool;
    }

    private readonly DescriptorPool _descriptorPool;

    /// <summary>Writes RGBA8 texels into the CPU shadow copy and marks the region dirty.</summary>
    public void SetData(int x, int y, int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (width <= 0 || height <= 0) return;

        x = Math.Clamp(x, 0, Width);
        y = Math.Clamp(y, 0, Height);
        int copyWidth = Math.Min(width, Width - x);
        int copyHeight = Math.Min(height, Height - y);
        if (copyWidth <= 0 || copyHeight <= 0) return;

        for (int row = 0; row < copyHeight; row++)
        {
            var src = rgba.Slice(row * width * 4, copyWidth * 4);
            var dst = _shadow.AsSpan(((y + row) * Width + x) * 4, copyWidth * 4);
            src.CopyTo(dst);
        }

        _dirtyMinX = Math.Min(_dirtyMinX, x);
        _dirtyMinY = Math.Min(_dirtyMinY, y);
        _dirtyMaxX = Math.Max(_dirtyMaxX, x + copyWidth - 1);
        _dirtyMaxY = Math.Max(_dirtyMaxY, y + copyHeight - 1);
    }

    /// <summary>
    /// Records a copy of the dirty rows into the image. Must be called outside of a dynamic rendering scope.
    /// </summary>
    public void RecordUpload(CommandBuffer cmd, uint frameIndex)
    {
        if (!IsDirty) return;

        // Upload whole rows covering the dirty rect: one contiguous staging range, one copy region.
        int firstRow = _dirtyMinY;
        int rowCount = _dirtyMaxY - _dirtyMinY + 1;
        int rowBytes = Width * 4;

        var staging = _staging[frameIndex % (uint)_staging.Length];
        // Each row has its own place there, so that a second upload in the same frame can't change what the first one copies.
        Marshal.Copy(_shadow, firstRow * rowBytes, (nint)staging.MappedPtr + firstRow * rowBytes, rowCount * rowBytes);

        ImageMemoryBarrier toTransfer = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = ImageLayout.ShaderReadOnlyOptimal,
            NewLayout = ImageLayout.TransferDstOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = Image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            SrcAccessMask = AccessFlags.ShaderReadBit,
            DstAccessMask = AccessFlags.TransferWriteBit
        };
        _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.FragmentShaderBit, PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &toTransfer);

        BufferImageCopy region = new()
        {
            BufferOffset = (ulong)(firstRow * rowBytes),
            BufferRowLength = 0,
            BufferImageHeight = 0,
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageOffset = new Offset3D(0, firstRow, 0),
            ImageExtent = new Extent3D((uint)Width, (uint)rowCount, 1)
        };
        _vk.CmdCopyBufferToImage(cmd, staging.Handle, Image, ImageLayout.TransferDstOptimal, 1, &region);

        ImageMemoryBarrier toShader = toTransfer with
        {
            OldLayout = ImageLayout.TransferDstOptimal,
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            SrcAccessMask = AccessFlags.TransferWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit
        };
        _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit, 0, 0, null, 0, null, 1, &toShader);

        _dirtyMinX = _dirtyMinY = int.MaxValue;
        _dirtyMaxX = _dirtyMaxY = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var set = DescriptorSet;
        if (set.Handle != 0) _vk.FreeDescriptorSets(_device, _descriptorPool, 1, &set);

        foreach (var buffer in _staging)
            buffer.Dispose();

        _vk.DestroyImageView(_device, View, null);
        _vk.DestroyImage(_device, Image, null);
        _vk.FreeMemory(_device, Memory, null);
    }
}

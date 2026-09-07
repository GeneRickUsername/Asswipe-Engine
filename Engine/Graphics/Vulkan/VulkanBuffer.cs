using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Graphics.Vulkan;


public unsafe class VulkanBuffer : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;

    public Buffer Handle { get; }
    public DeviceMemory Memory { get; }
    public ulong Size { get; }
    public void* MappedPtr { get; private set; }

    public VulkanBuffer(Vk vk, Device device, Buffer handle, DeviceMemory memory, ulong size, void* mappedPtr = null)
    {
        _vk = vk;
        _device = device;
        Handle = handle;
        Memory = memory;
        Size = size;
        MappedPtr = mappedPtr;
    }

    public void MapAndCopy<T>(ReadOnlySpan<T> data) where T : unmanaged
    {
        fixed (T* srcPtr = data)
        {
            ulong dataSize = (ulong)(sizeof(T) * data.Length);

            if (MappedPtr != null)
            {
                System.Buffer.MemoryCopy(srcPtr, MappedPtr, Size, dataSize);
            }
            else
            {
                void* mapPtr;
                _vk.MapMemory(_device, Memory, 0, dataSize, 0, &mapPtr);
                System.Buffer.MemoryCopy(srcPtr, mapPtr, Size, dataSize);
                _vk.UnmapMemory(_device, Memory);
            }
        }
    }

    public void CopyBufferToImage(Buffer buffer, Image image, uint width, uint height)
    {
        CommandBuffer cmd = BeginSingleTimeCommands();

        // 1. Transition Image Layout: Undefined -> TransferDstOptimal
        ImageMemoryBarrier barrierToTransfer = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = ImageLayout.Undefined,
            NewLayout = ImageLayout.TransferDstOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            SrcAccessMask = AccessFlags.None,
            DstAccessMask = AccessFlags.TransferWriteBit
        };

        _vk.CmdPipelineBarrier(
            cmd,
            PipelineStageFlags.TopOfPipeBit,
            PipelineStageFlags.TransferBit,
            0,
            0, null,
            0, null,
            1, &barrierToTransfer
        );

        // 2. Define the Buffer-to-Image Copy Region
        BufferImageCopy region = new()
        {
            BufferOffset = 0,
            BufferRowLength = 0,
            BufferImageHeight = 0,
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageOffset = new Offset3D(0, 0, 0),
            Extent = new Extent3D(width, height, 1)
        };

        _vk.CmdCopyBufferToImage(cmd, buffer, image, ImageLayout.TransferDstOptimal, 1, &region);

        // 3. Transition Image Layout: TransferDstOptimal -> ShaderReadOnlyOptimal
        ImageMemoryBarrier barrierToShader = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = ImageLayout.TransferDstOptimal,
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            SrcAccessMask = AccessFlags.TransferWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit
        };

        _vk.CmdPipelineBarrier(
            cmd,
            PipelineStageFlags.TransferBit,
            PipelineStageFlags.FragmentShaderBit,
            0,
            0, null,
            0, null,
            1, &barrierToShader
        );

        EndSingleTimeCommands(cmd);
    }

    public void Dispose()
    {
        if (MappedPtr != null)
        {
            _vk.UnmapMemory(_device, Memory);
            MappedPtr = null;
        }

        if (Handle.Handle != 0) _vk.DestroyBuffer(_device, Handle, null);
        if (Memory.Handle != 0) _vk.FreeMemory(_device, Memory, null);
    }
}

using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Graphics.Vulkan;


public unsafe class VulkanBuffer : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;

    public Buffer Handle { get; }
    public DeviceMemory Memory { get; }
    public ulong Size { get; }
    public void* MappedPtr { get; private set; }
    public ulong DeviceAddress { get; set; }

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

    public unsafe Span<T> GetMappedSpan<T>() where T : unmanaged
    {
        if (MappedPtr == null)
        {
            void* mapPtr;
            _vk.MapMemory(_device, Memory, 0, Size, 0, &mapPtr);
            MappedPtr = mapPtr;
        }

        int elementSize = sizeof(T);
        int count = (int)(Size / (ulong)elementSize);
        return new Span<T>(MappedPtr, count);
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

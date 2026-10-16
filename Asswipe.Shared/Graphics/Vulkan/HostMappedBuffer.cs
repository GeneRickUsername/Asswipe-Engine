using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Shared.Graphics.Vulkan;

public unsafe struct HostMappedBuffer
{
    public Buffer Buffer;
    public DeviceMemory Memory;
    public void* MappedPtr;
}


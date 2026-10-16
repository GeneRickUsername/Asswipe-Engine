using Buffer = Silk.NET.Vulkan.Buffer;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

public unsafe struct HostMappedBuffer
{
    public Buffer Buffer;
    public DeviceMemory Memory;
    public void* MappedPtr;
}


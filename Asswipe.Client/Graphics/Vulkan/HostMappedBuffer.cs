using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Graphics.Vulkan;

public unsafe struct HostMappedBuffer
{
    public Buffer Buffer;
    public DeviceMemory Memory;
    public void* MappedPtr;
}


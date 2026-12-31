using Asswipe.Client.Graphics.Buffers;

namespace Asswipe.Client.Components.Graphics;

public struct LightBufferContext
{
    public unsafe GpuLightData* HostLightsPtr;
    public int MaxLights;
    public uint ActiveLightCount;
}

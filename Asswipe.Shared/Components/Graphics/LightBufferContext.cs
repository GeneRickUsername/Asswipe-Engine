using Asswipe.Shared.Graphics.Buffers;

namespace Asswipe.Shared.Components.Graphics;

public struct LightBufferContext
{
    public unsafe GpuLightProbeData* HostProbesPtr;
    public unsafe GpuLightData* HostLightsPtr;
    public int MaxProbes;
    public int MaxLights;
    public uint ActiveProbeCount;
    public uint ActiveLightCount;
}

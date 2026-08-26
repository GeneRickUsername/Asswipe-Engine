using Asswipe.Engine.Graphics.Buffers;

namespace Asswipe.Engine.Components.Graphics;

public struct LightBufferContext
{
    public unsafe GpuLightProbeData* HostProbesPtr;
    public unsafe GpuLightData* HostLightsPtr;
    public int MaxProbes;
    public int MaxLights;
    public uint ActiveProbeCount;
    public uint ActiveLightCount;
}

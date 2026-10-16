using Asswipe.Shared.Graphics.Buffers;
using Asswipe.Engine;

namespace Asswipe.Client.Components.Graphics;

public struct LightBufferContext
{
    public unsafe GpuLightProbeData* HostProbesPtr;
    public unsafe GpuLightData* HostLightsPtr;
    public int MaxProbes;
    public int MaxLights;
    public uint ActiveProbeCount;
    public uint ActiveLightCount;
}

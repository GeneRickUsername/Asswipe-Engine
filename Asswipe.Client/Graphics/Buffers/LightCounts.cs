using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct LightCounts
{
    public uint ActiveProbeCount;
    public uint ActiveLightCount;
}

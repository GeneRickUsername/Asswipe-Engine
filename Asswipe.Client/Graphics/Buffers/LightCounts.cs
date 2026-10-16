using System.Runtime.InteropServices;

namespace Asswipe.Shared.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct LightCounts
{
    public uint ActiveProbeCount;
    public uint ActiveLightCount;
}
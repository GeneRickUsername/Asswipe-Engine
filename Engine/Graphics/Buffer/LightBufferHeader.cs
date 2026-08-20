using System.Runtime.InteropServices;

namespace Asswipe.Engine.Graphics.Buffer;

[StructLayout(LayoutKind.Sequential)]
public struct LightBufferHeader
{
    public uint LightCount;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}
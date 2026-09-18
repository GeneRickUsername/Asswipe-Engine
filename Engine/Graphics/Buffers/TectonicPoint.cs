using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Engine.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential, Size = 32)]
public struct TectonicPoint
{
    public Vector3 Position;   // 12 bytes
    public float BaseHeight;   // 4 bytes  -> Total 16 bytes (vec4 boundary)
    public Vector3 Velocity;   // 12 bytes
    public float CrustType;    // 4 bytes  -> Total 16 bytes (vec4 boundary)
}
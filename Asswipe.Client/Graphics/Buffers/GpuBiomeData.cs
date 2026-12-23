using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Explicit, Size = 64)]
public struct GpuBiomeData
{
    [FieldOffset(0)] public Vector4 Color;         // 16 bytes
    [FieldOffset(16)] public float Precipitation; // 4 bytes
    [FieldOffset(20)] public float Temperature;   // 4 bytes (normalized 0.0 - 1.0)
    [FieldOffset(24)] public uint GroundLayer;    // layer in the ground texture arrays
    [FieldOffset(32)] public Vector4 ColorB;       // 16 bytes
    [FieldOffset(48)] public Vector4 ColorC;       // 16 bytes
}
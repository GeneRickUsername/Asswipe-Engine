using System.Numerics;
using System.Runtime.InteropServices;

using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct TerrainInstanceData
{
    public Vector2D<float> NodePosition; // 8 bytes
    public float NodeSize;               // 4 bytes
    public uint FaceIndex;               // 4 bytes (Total: 16 bytes)
    public float PlanetRadius;           // 4 bytes
    public float MaxElevation;           // 4 bytes
    public Vector2 _padding1;            // 8 bytes (Total: 16 bytes)
    public Vector4 PlanetCenter;         // 16 bytes (Total: 16 bytes)
}

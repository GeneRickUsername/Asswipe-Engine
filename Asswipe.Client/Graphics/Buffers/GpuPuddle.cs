using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

/// <summary>One puddle for the puddle shader (std430, 64 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuPuddle
{
    public Vector4 CenterRadius; // xyz world centre on its surface, w radius (m)
    public Vector4 Color;        // linear RGBA: the fluids' colours mixed by volume
    public Vector4 Params;       // xy noise seed, z roughness, w specular
    public Vector4 Normal;       // xyz away from the surface (world)
}

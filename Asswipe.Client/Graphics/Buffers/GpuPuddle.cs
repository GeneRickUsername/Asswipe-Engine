using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

/// <summary>One puddle for the puddle shader (std430, 48 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuPuddle
{
    public Vector4 CenterRadius; // xyz world centre on the ground, w radius (m)
    public Vector4 Color;        // linear RGBA: the fluids' colours mixed by volume
    public Vector4 Params;       // xy noise seed, z roughness, w specular
}

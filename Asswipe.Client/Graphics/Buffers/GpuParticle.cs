using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

/// <summary>std430 mirror of <c>Particle</c> in particle.vert (64 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuParticle
{
    public Vector4 PositionSize;    // xyz world position, w size (metres)
    public Vector4 VelocityStretch; // xyz velocity (m/s), w stretch: seconds of motion the quad is stretched along (0 = round billboard, -1 = lying flat on the ground)
    public Vector4 Color;           // linear RGBA
    public Vector4 Material;        // x roughness, y specular: the liquid's values in the g-buffer (RT2)
}

using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Engine.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct GpuLightData
{
    public Vector4 PositionWS;  // xyz: World Pos, w: Range/Radius
    public Vector4 Color;       // rgb: RGB * Intensity, w: 0 = Point, 1 = Spot
    public Vector4 DirectionWS; // xyz: Normalized Direction, w: Inner Cone Cosine
    public Vector4 SpotParams;  // x: Outer Cone Cosine, y: Shadow Index, zw: Padding
}

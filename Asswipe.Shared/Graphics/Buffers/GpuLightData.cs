using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Shared.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct GpuLightData
{
    public Vector4 PositionWS;
    public Vector4 DirectionWS;
    public Vector4 Color;
    public Matrix4x4 LightViewProj; 
    public Vector4 SpotParams;
}

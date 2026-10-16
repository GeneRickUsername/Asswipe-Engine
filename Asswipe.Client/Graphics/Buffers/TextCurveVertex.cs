using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct TextCurveVertex
{
    public Vector3 Position; // X, Y, Z (Z = 0.0f for planar text)
    public Vector3 Normal;   // (0, 0, 1) pointing facing out
    public Vector2 UV;       // Loop-Blinn control UVs
    public Vector4 Color;    // RGBA
}

using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Engine.Graphics;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct TextCurveVertex
{
    public Vector2 Position; // Screen-space or normalized UI coordinates (-1 to 1)
    public Vector2 UV;       // Curve control parameters (u, v)
    public Vector4 Color;    // RGBA Tint/Color
}
using System.Numerics;

namespace Asswipe.Shared.Components.UI;

/// <summary>One immediate-mode shape on a <see cref="WidgetCanvasComponent"/> (framebuffer pixels, sRGB colour).</summary>
public struct CanvasPrimitive
{
    public CanvasPrimitiveKind Kind;
    public Vector2 A;
    public Vector2 B;
    public float Size;
    public Vector4 Color;
}


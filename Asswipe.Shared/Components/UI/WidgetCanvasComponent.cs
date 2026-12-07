using System.Numerics;

namespace Asswipe.Shared.Components.UI;

public enum CanvasPrimitiveKind : byte
{
    /// <summary>A screen-space segment from <see cref="CanvasPrimitive.A"/> to <see cref="CanvasPrimitive.B"/>, <see cref="CanvasPrimitive.Size"/> px thick.</summary>
    Line = 0,
    /// <summary>A round point at <see cref="CanvasPrimitive.A"/>, <see cref="CanvasPrimitive.Size"/> px across.</summary>
    Dot,
}

/// <summary>One immediate-mode shape on a <see cref="WidgetCanvasComponent"/> (framebuffer pixels, sRGB colour).</summary>
public struct CanvasPrimitive
{
    public CanvasPrimitiveKind Kind;
    public Vector2 A;
    public Vector2 B;
    public float Size;
    public Vector4 Color;
}

/// <summary>
/// Immediate-mode vector shapes (lines and dots) drawn by WidgetRenderSystem with the widget, after its panel and text and
/// before its children, so 3D overlays (editor wireframes, debug lines) sit under the panels laid out on top of them.
/// Whatever owns the widget refills <see cref="Items"/> every frame (see the client's <c>OverlayPen</c>).
/// </summary>
public struct WidgetCanvasComponent : IComponent
{
    [YamlDotNet.Serialization.YamlIgnore] public List<CanvasPrimitive> Items;

    public WidgetCanvasComponent()
    {
        Items = new List<CanvasPrimitive>();
    }
}

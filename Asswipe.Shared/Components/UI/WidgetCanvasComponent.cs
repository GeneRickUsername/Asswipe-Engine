using System.Numerics;

namespace Asswipe.Shared.Components.UI;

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


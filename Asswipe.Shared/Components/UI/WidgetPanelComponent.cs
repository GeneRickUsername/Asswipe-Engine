using System.Numerics;

namespace Asswipe.Shared.Components.UI;

/// <summary>Draws a filled (optionally rounded and bordered) rectangle behind the widget's content.</summary>
public struct WidgetPanelComponent : IComponent
{
    /// <summary>sRGB colour, components 0..1.</summary>
    public Vector4 Color;
    public Vector4 BorderColor;
    public float BorderThickness;
    public float CornerRadius;

    public WidgetPanelComponent()
    {
        Color = new Vector4(0.12f, 0.12f, 0.12f, 1f);
        BorderColor = new Vector4(0f, 0f, 0f, 0f);
        BorderThickness = 0f;
        CornerRadius = 0f;
    }
}

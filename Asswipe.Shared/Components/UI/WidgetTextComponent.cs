using System.Numerics;

namespace Asswipe.Shared.Components.UI;

/// <summary>Draws a string with a FontPrototype font inside the widget's rect.</summary>
public struct WidgetTextComponent : IComponent
{
    public string Text;

    /// <summary>FontPrototype id.</summary>
    public string Font;

    /// <summary>Size in pixels. 0 uses the font prototype's DefaultSize.</summary>
    public float FontSize;

    /// <summary>sRGB colour, components 0..1.</summary>
    public Vector4 Color;

    public WidgetAlignment HorizontalAlignment;
    public WidgetAlignment VerticalAlignment;

    /// <summary>Left, Top, Right, Bottom. Also used for auto-sizing.</summary>
    public Vector4 Padding;

    public WidgetTextComponent()
    {
        Text = string.Empty;
        Font = "default";
        FontSize = 0f;
        Color = Vector4.One;
        HorizontalAlignment = WidgetAlignment.Center;
        VerticalAlignment = WidgetAlignment.Center;
        Padding = Vector4.Zero;
    }
}

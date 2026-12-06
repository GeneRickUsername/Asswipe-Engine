using System.Numerics;

namespace Asswipe.Shared.Components.UI;

public enum WidgetLayoutDirection : byte
{
    Vertical,
    Horizontal
}

public enum WidgetAlignment : byte
{
    Start,
    Center,
    End,
    Stretch
}

/// <summary>
/// Turns a widget into a stacking container: visible children are placed one after another along
/// <see cref="Direction"/>, separated by <see cref="Spacing"/>, inside <see cref="Padding"/>.
/// </summary>
public struct WidgetLayoutComponent : IComponent
{
    public WidgetLayoutDirection Direction;
    public float Spacing;

    /// <summary>Left, Top, Right, Bottom.</summary>
    public Vector4 Padding;

    /// <summary>Alignment of children on the cross axis.</summary>
    public WidgetAlignment CrossAlignment;

    /// <summary>Alignment of the whole run of children on the main axis (when the container is larger).</summary>
    public WidgetAlignment MainAlignment;

    public WidgetLayoutComponent()
    {
        Direction = WidgetLayoutDirection.Vertical;
        Spacing = 0f;
        Padding = Vector4.Zero;
        CrossAlignment = WidgetAlignment.Stretch;
        MainAlignment = WidgetAlignment.Start;
    }
}

using System.Numerics;

namespace Asswipe.Shared.Components.UI;

/// <summary>
/// Drives WidgetPanel.Color from WidgetInteractable state (normal / hovered / pressed / disabled).
/// </summary>
public struct WidgetStateColorsComponent : IComponent
{
    public Vector4 Normal;
    public Vector4 Hovered;
    public Vector4 Pressed;
    public Vector4 Disabled;

    public WidgetStateColorsComponent()
    {
        Normal = new Vector4(0.2f, 0.2f, 0.2f, 1f);
        Hovered = new Vector4(0.27f, 0.27f, 0.27f, 1f);
        Pressed = new Vector4(0.15f, 0.15f, 0.15f, 1f);
        Disabled = new Vector4(0.1f, 0.1f, 0.1f, 0.6f);
    }
}

using System.Numerics;

namespace Asswipe.Shared.Components.UI;

/// <summary>On the panel that shows a held device's screen up close (<c>- type: DevicePanel</c>): its colors and words. {0} is the key that frees the mouse.</summary>
public struct DevicePanelComponent : IComponent
{
    public Vector4 TextColor = Vector4.One, ButtonColor = Vector4.One, PointedColor = Vector4.One;
    public string Hint = string.Empty, TypingHint = string.Empty, DarkHint = string.Empty;

    public DevicePanelComponent() { }
}

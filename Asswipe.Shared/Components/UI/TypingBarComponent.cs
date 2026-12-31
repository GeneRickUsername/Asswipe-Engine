namespace Asswipe.Shared.Components.UI;

/// <summary>On the bar that takes what is typed for a device or a machine's keyboard (<c>- type: TypingBar</c>): what it says. {0} is the key that frees the mouse.</summary>
public struct TypingBarComponent : IComponent
{
    public string ReadHint = string.Empty, GlassHint = string.Empty, TypingHint = string.Empty, DarkHint = string.Empty, KeyboardHint = string.Empty;

    public TypingBarComponent() { }
}

namespace Asswipe.Shared.Components.UI;

/// <summary>
/// Makes a widget a hit-test target. WidgetInteractionSystem writes the state fields every frame.
/// </summary>
public struct WidgetInteractableComponent : IComponent
{
    public bool Enabled;

    /// <summary>When hovered/pressed, gameplay mouse input is suppressed (Input.IsMouseCapturedByUi).</summary>
    public bool BlocksInput;

    [YamlDotNet.Serialization.YamlIgnore] public bool IsHovered;
    [YamlDotNet.Serialization.YamlIgnore] public bool IsPressed;

    /// <summary>True for exactly one frame after a press and release over this widget.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public bool Clicked;
    [YamlDotNet.Serialization.YamlIgnore] public bool IsFocused;

    public WidgetInteractableComponent()
    {
        Enabled = true;
        BlocksInput = true;
    }
}

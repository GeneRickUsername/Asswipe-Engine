namespace Asswipe.Shared.Components.UI;

/// <summary>
/// Editable single-line text field. Needs WidgetText (draws the value) and WidgetInteractable (focus by click).
/// While focused, WidgetTextInputSystem routes GLFW char/key input here and marks the keyboard as captured.
/// Enter raises <see cref="WidgetTextSubmittedEvent"/>.
/// </summary>
public struct WidgetTextInputComponent : IComponent
{
    /// <summary>Shown (dimmed) while the value is empty.</summary>
    public string Placeholder;
    public int MaxLength;

    /// <summary>Passed along with the submit event so handlers can tell fields apart.</summary>
    public string Action;

    /// <summary>Clear the field after Enter.</summary>
    public bool ClearOnSubmit;

    /// <summary>Characters never inserted (e.g. the console toggle key).</summary>
    public string BlockedCharacters;

    /// <summary>Draw asterisks instead of the value (passwords).</summary>
    public bool Masked;

    /// <summary>Select the whole value when the field gains focus, so typing replaces it (inspector fields).</summary>
    public bool SelectAllOnFocus;

    /// <summary>
    /// A value in an editor: clicking away submits what was typed (if it changed), Enter submits and lets go of the keyboard
    /// so that shortcuts work again, and Escape brings back the value it had.
    /// </summary>
    public bool CommitOnBlur;

    [YamlDotNet.Serialization.YamlIgnore] public float CaretBlink;

    /// <summary>Whole value selected (Ctrl+A or SelectAllOnFocus): the next edit replaces it.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public bool AllSelected;

    public WidgetTextInputComponent()
    {
        Placeholder = string.Empty;
        MaxLength = 256;
        Action = string.Empty;
        ClearOnSubmit = false;
        BlockedCharacters = string.Empty;
        CaretBlink = 0f;
    }
}



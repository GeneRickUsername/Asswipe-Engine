namespace Asswipe.Shared.Components.UI;

/// <summary>Ctrl and this key click the widget while it is on the screen (<c>- type: WidgetShortcut</c>).</summary>
public struct WidgetShortcutComponent : IComponent
{
    /// <summary>The key's name, such as S.</summary>
    public string Key;

    public WidgetShortcutComponent() => Key = string.Empty;
}

namespace Asswipe.Shared.Components.UI;

/// <summary>
/// Raises a <see cref="WidgetClickedEvent"/> carrying <see cref="Action"/> when the widget is clicked,
/// so game code can react with an [Event] handler instead of polling.
/// </summary>
public struct WidgetClickActionComponent : IComponent
{
    public string Action;

    public WidgetClickActionComponent()
    {
        Action = string.Empty;
    }
}

public readonly record struct WidgetClickedEvent(Entity Widget, string Action);

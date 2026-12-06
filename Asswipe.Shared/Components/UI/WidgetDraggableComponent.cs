namespace Asswipe.Shared.Components.UI;

/// <summary>
/// Dragging with the left mouse button moves the widget (or its whole tree when <see cref="MoveRoot"/>,
/// e.g. a window title bar). Requires WidgetInteractable. Only affects widgets not placed by a WidgetLayout.
/// </summary>
public struct WidgetDraggableComponent : IComponent
{
    public bool MoveRoot;

    [YamlDotNet.Serialization.YamlIgnore] public bool IsDragging;
}

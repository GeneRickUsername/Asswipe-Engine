namespace Asswipe.Shared.Components.UI;

/// <summary>A slider was moved.</summary>
/// <param name="Done">It has been let go.</param>
public readonly record struct WidgetSliderEvent(Entity Widget, string Action, float Value, bool Done);

namespace Asswipe.Shared.Components.UI;

/// <summary>A widget showing the icon of an entity prototype, centred and square inside its rect.</summary>
public struct WidgetImageComponent : IComponent
{
    /// <summary>Entity prototype id; empty shows nothing.</summary>
    public string Icon;
    /// <summary>Pixels left clear around the picture.</summary>
    public float Inset;
}

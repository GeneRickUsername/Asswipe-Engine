namespace Asswipe.Shared.Components.UI;

/// <summary>
/// Marks the top of a widget tree. Roots are laid out against the framebuffer and drawn in ascending
/// <see cref="Layer"/> order (higher layers draw on top and win hit-tests).
/// </summary>
public struct WidgetRootComponent : IComponent
{
    public int Layer;
}

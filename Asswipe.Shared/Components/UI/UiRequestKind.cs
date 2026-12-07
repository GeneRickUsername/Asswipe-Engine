namespace Asswipe.Shared.Components.UI;

public enum UiRequestKind : byte
{
    /// <summary>Show screen <see cref="UiRequestComponent.Target"/> (empty = close all screens, i.e. in-game).</summary>
    ShowScreen,
    ToggleVisualizer,
    OpenVisualizer,
    CloseVisualizer,
    Quit
}


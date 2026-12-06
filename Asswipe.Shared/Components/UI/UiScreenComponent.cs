namespace Asswipe.Shared.Components.UI;

/// <summary>
/// Marks the root widget of the active full-screen menu (main menu, server browser, ...).
/// UiScreenSystem keeps at most one alive and despawns the whole tree on navigation.
/// </summary>
public struct UiScreenComponent : IComponent
{
    public string ScreenId;

    /// <summary>Screen shown when Escape is pressed on this one (empty = Escape does nothing).</summary>
    public string Back;

    public UiScreenComponent()
    {
        ScreenId = string.Empty;
        Back = string.Empty;
    }
}

/// <summary>Marks the root widget of an open visualizer window (profiler, entity profiler, frame graph).</summary>
public struct UiVisualizerComponent : IComponent
{
    public string VisualizerId;

    /// <summary>Text written into the window's "Title" widget when it opens.</summary>
    public string Title;

    /// <summary>Optional argument the window was opened with (e.g. an entity id for the entity profiler).</summary>
    public string Argument;

    public UiVisualizerComponent()
    {
        VisualizerId = string.Empty;
        Title = string.Empty;
        Argument = string.Empty;
    }
}

public enum UiRequestKind : byte
{
    /// <summary>Show screen <see cref="UiRequestComponent.Target"/> (empty = close all screens, i.e. in-game).</summary>
    ShowScreen,
    ToggleVisualizer,
    OpenVisualizer,
    CloseVisualizer,
    Quit
}

/// <summary>
/// One-shot UI command stored as its own entity. Click handlers and console commands create these instead of
/// spawning/despawning widgets directly (which could happen mid-iteration); the UI systems consume and destroy them.
/// </summary>
public struct UiRequestComponent : IComponent
{
    public UiRequestKind Kind;
    public string Target;
    public string Argument;

    public UiRequestComponent()
    {
        Kind = UiRequestKind.ShowScreen;
        Target = string.Empty;
        Argument = string.Empty;
    }
}

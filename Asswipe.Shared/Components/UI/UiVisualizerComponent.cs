namespace Asswipe.Shared.Components.UI;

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


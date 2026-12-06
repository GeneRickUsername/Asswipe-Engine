namespace Asswipe.Shared.Components.UI;

public enum ConsoleLineKind : byte
{
    Input,
    Output,
    Success,
    Error
}

/// <summary>
/// State of the developer console, stored on its root widget. The console stays spawned and is shown/hidden
/// through WidgetComponent.Visible; output and command history live here.
/// </summary>
public struct DevConsoleComponent : IComponent
{
    public bool Open;

    [YamlDotNet.Serialization.YamlIgnore] public List<(string Text, ConsoleLineKind Kind)> Lines;
    [YamlDotNet.Serialization.YamlIgnore] public List<string> History;

    /// <summary>Index into History while browsing with Up/Down; History.Count when editing a new line.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public int HistoryCursor;
    [YamlDotNet.Serialization.YamlIgnore] public bool Dirty;

    public DevConsoleComponent()
    {
        Open = false;
        Lines = new List<(string, ConsoleLineKind)>();
        History = new List<string>();
        HistoryCursor = 0;
        Dirty = true;
    }
}

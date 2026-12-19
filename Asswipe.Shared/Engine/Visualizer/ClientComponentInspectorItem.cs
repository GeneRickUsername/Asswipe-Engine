using System.Collections.ObjectModel;

namespace Asswipe.Shared.Engine.Visualizer;

public class ClientComponentInspectorItem
{
    public string ComponentName { get; set; } = string.Empty;
    public ObservableCollection<ClientFieldInspectorItem> Fields { get; } = new();
}


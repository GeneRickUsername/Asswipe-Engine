using System.Collections.ObjectModel;

namespace Asswipe.Shared.Engine.Visualizer;

public class ClientEntityInspectorItem
{
    public Id EntityId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public ObservableCollection<ClientComponentInspectorItem> Components { get; } = new();
}

public class ClientComponentInspectorItem
{
    public string ComponentName { get; set; } = string.Empty;
    public ObservableCollection<ClientFieldInspectorItem> Fields { get; } = new();
}

public class ClientFieldInspectorItem
{
    public string FieldName { get; set; } = string.Empty;
    public string FieldValue { get; set; } = string.Empty;
}
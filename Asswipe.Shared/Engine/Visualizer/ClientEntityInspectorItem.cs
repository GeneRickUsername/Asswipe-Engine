using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Asswipe.Shared.Engine.Visualizer;

public class ClientEntityInspectorItem
{
    public int EntityId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public ObservableCollection<ClientComponentInspectorItem> Components { get; } = new();
    public ObservableCollection<ClientEntityInspectorItem> Children { get; } = new();
}


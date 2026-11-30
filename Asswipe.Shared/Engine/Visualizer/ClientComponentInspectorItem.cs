using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Asswipe.Shared.Engine.Visualizer;

public class ClientComponentInspectorItem
{
    public string ComponentName { get; set; } = string.Empty;
    public ObservableCollection<ClientFieldInspectorItem> Fields { get; } = new();
}


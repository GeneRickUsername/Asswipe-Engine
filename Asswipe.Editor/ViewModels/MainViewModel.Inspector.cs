using System;
using System.Collections.ObjectModel;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Debug;

namespace Asswipe.Editor.ViewModels;

public sealed partial class MainViewModel
{
    public ObservableCollection<ClientEntityInspectorItem> ClientEntities { get; } = new();

    private void RefreshClientInspector()
    {
        ulong selectedId = _selectedClientEntity?.EntityId ?? 0;
        ClientEntities.Clear();

        // Safely pull cached snapshot from the engine metrics bridge
        var snapshot = EngineMetrics.GetInspectorEntities();
        foreach (var item in snapshot)
        {
            ClientEntities.Add(item);

            if (item.EntityId == selectedId)
            {
                _selectedClientEntity = item;
            }
        }
    }
}
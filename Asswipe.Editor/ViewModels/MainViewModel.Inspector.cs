using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Visualizer;

namespace Asswipe.Editor.ViewModels;

public sealed partial class MainViewModel
{
    public ObservableCollection<ClientEntityInspectorItem> ClientEntities { get; } = new();

    private void RefreshClientInspector()
    {
        var snapshot = EngineMetrics.GetInspectorEntities();
        var selectedId = SelectedClientEntity?.EntityId ?? 0;

        SyncEntityCollection(ClientEntities, snapshot);

        if (SelectedClientEntity == null && selectedId != 0)
            SelectedClientEntity = FindEntityRecursive(ClientEntities, selectedId);
    }

    private void SyncEntityCollection(
        ObservableCollection<ClientEntityInspectorItem> targetCollection,
        List<ClientEntityInspectorItem> sourceItems)
    {
        for (int i = targetCollection.Count - 1; i >= 0; i--)
        {
            var existing = targetCollection[i];
            if (!sourceItems.Any(s => s.EntityId == existing.EntityId))
            {
                targetCollection.RemoveAt(i);
            }
        }

        foreach (var newItem in sourceItems)
        {
            var existing = targetCollection.FirstOrDefault(e => e.EntityId == newItem.EntityId);
            if (existing == null)
            {
                targetCollection.Add(newItem);
            }
            else
            {
                existing.DisplayName = newItem.DisplayName;
                SyncComponentsInPlace(existing, newItem);
                SyncEntityCollection(existing.Children, newItem.Children.ToList());
            }
        }
    }

    private static void SyncComponentsInPlace(
        ClientEntityInspectorItem existing,
        ClientEntityInspectorItem newItem)
    {
        for (int c = existing.Components.Count - 1; c >= 0; c--)
        {
            var existingComp = existing.Components[c];
            if (!newItem.Components.Any(nc => nc.ComponentName == existingComp.ComponentName))
            {
                existing.Components.RemoveAt(c);
            }
        }

        foreach (var newComp in newItem.Components)
        {
            var existingComp = existing.Components.FirstOrDefault(c => c.ComponentName == newComp.ComponentName);
            if (existingComp == null)
            {
                existing.Components.Add(newComp);
            }
            else
            {
                for (int f = existingComp.Fields.Count - 1; f >= 0; f--)
                {
                    var existingField = existingComp.Fields[f];
                    if (!newComp.Fields.Any(nf => nf.FieldName == existingField.FieldName))
                    {
                        existingComp.Fields.RemoveAt(f);
                    }
                }

                foreach (var newField in newComp.Fields)
                {
                    var existingField = existingComp.Fields.FirstOrDefault(f => f.FieldName == newField.FieldName);
                    if (existingField == null)
                    {
                        existingComp.Fields.Add(newField);
                    }
                    else
                    {
                        existingField.FieldValue = newField.FieldValue;
                    }
                }
            }
        }
    }

    partial void OnSelectedClientEntityChanged(ClientEntityInspectorItem? value)
    {
        EngineMetrics.RequestedInspectorEntityId = value?.EntityId ?? 0;
    }

    private static ClientEntityInspectorItem? FindEntityRecursive(
        IEnumerable<ClientEntityInspectorItem> items,
        int targetId)
    {
        foreach (var item in items)
        {
            if (item.EntityId == targetId)
                return item;

            var match = FindEntityRecursive(item.Children, targetId);
            if (match != null)
                return match;
        }

        return null;
    }
}
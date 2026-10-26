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
        ulong selectedId = SelectedClientEntity?.EntityId ?? 0;

        // 1. Remove entities that are no longer in the engine snapshot
        for (int i = ClientEntities.Count - 1; i >= 0; i--)
        {
            var existing = ClientEntities[i];
            if (!snapshot.Any(s => s.EntityId == existing.EntityId))
            {
                ClientEntities.RemoveAt(i);
            }
        }

        // 2. Add new entities or update existing ones in-place
        foreach (var newItem in snapshot)
        {
            var existing = ClientEntities.FirstOrDefault(e => e.EntityId == newItem.EntityId);
            if (existing == null)
            {
                // Brand new entity entered view
                ClientEntities.Add(newItem);
            }
            else
            {
                // Update display name
                existing.DisplayName = newItem.DisplayName;

                // --- DEEP SYNC COMPONENTS IN-PLACE ---

                // Remove components that no longer exist on this entity
                for (int c = existing.Components.Count - 1; c >= 0; c--)
                {
                    var existingComp = existing.Components[c];
                    if (!newItem.Components.Any(nc => nc.ComponentName == existingComp.ComponentName))
                    {
                        existing.Components.RemoveAt(c);
                    }
                }

                // Add new components or update existing ones
                foreach (var newComp in newItem.Components)
                {
                    var existingComp = existing.Components.FirstOrDefault(c => c.ComponentName == newComp.ComponentName);
                    if (existingComp == null)
                    {
                        existing.Components.Add(newComp);
                    }
                    else
                    {
                        // --- DEEP SYNC FIELDS IN-PLACE ---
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
                                // Update field values smoothly in real-time without recreating UI elements
                                existingField.FieldValue = newField.FieldValue;
                            }
                        }
                    }
                }
            }
        }

        // 3. Maintain selection cleanly without resetting container focus
        if (SelectedClientEntity == null && selectedId != 0)
        {
            SelectedClientEntity = ClientEntities.FirstOrDefault(e => e.EntityId == selectedId);
        }
    }

    partial void OnSelectedClientEntityChanged(ClientEntityInspectorItem? value)
    {
        EngineMetrics.RequestedInspectorEntityId = value?.EntityId ?? 0;
    }
}
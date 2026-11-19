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

public class ClientComponentInspectorItem
{
    public string ComponentName { get; set; } = string.Empty;
    public ObservableCollection<ClientFieldInspectorItem> Fields { get; } = new();
}

public sealed class ClientFieldInspectorItem : INotifyPropertyChanged
{
    private string _fieldName = string.Empty;
    private string _fieldValue = string.Empty;

    public string FieldName
    {
        get => _fieldName;
        set
        {
            if (_fieldName != value)
            {
                _fieldName = value;
                OnPropertyChanged();
            }
        }
    }

    public string FieldValue
    {
        get => _fieldValue;
        set
        {
            if (_fieldValue != value)
            {
                _fieldValue = value;
                OnPropertyChanged(); // <-- This tells Avalonia to update the UI text instantly!
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
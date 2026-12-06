using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Asswipe.Shared.Engine.Visualizer;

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
                OnPropertyChanged(); // Notifies any bound UI (e.g. widget text) that the value changed
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}


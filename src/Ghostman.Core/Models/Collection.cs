using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;

namespace Ghostman.Core.Models;

public class Collection : INotifyPropertyChanged
{
    string name = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Notifies on change so a rename shows up in the tree.</summary>
    public string Name
    {
        get => name;
        set
        {
            if (name == value) return;
            name = value;
            PropertyChanged?.Invoke(this, new(nameof(Name)));
        }
    }

    public ObservableCollection<RequestDef> Requests { get; set; } = new();

    /// <summary>Independent deep copy, requests and their saved responses included.</summary>
    public Collection Duplicate() => JsonSerializer.Deserialize<Collection>(JsonSerializer.Serialize(this))!;

    public override string ToString() => Name;
}

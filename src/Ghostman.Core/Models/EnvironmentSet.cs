using System.Collections.ObjectModel;
using System.ComponentModel;

namespace Ghostman.Core.Models;

public class EnvironmentSet : INotifyPropertyChanged
{
    string name = "";
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Stays the same through renames (ADR 0029).</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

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

    public ObservableCollection<Variable> Vars { get; set; } = new();
    public override string ToString() => Name;
}

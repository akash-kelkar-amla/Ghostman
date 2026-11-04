using System.Collections.ObjectModel;

namespace Ghostman.Core.Models;

public class EnvironmentSet
{
    public string Name { get; set; } = "";
    public ObservableCollection<Variable> Vars { get; set; } = new();
    public override string ToString() => Name;
}

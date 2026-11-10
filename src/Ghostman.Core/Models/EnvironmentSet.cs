using System.Collections.ObjectModel;

namespace Ghostman.Core.Models;

public class EnvironmentSet
{
    /// <summary>Stays the same through renames (ADR 0029).</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public ObservableCollection<Variable> Vars { get; set; } = new();
    public override string ToString() => Name;
}

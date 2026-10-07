using System.Collections.ObjectModel;

namespace Ghostman.Core.Models;

public class Collection
{
    public string Name { get; set; } = "";
    public ObservableCollection<RequestDef> Requests { get; set; } = new();
    public override string ToString() => Name;
}

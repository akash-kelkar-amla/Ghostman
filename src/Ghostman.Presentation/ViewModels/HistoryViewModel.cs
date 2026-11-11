using System.Collections.ObjectModel;
using Ghostman.Mvvm;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

public class HistoryViewModel : ObservableObject
{
    public const int MaxItems = 100;

    public HistoryViewModel(ObservableCollection<RequestDef> items) => Items = items;

    public ObservableCollection<RequestDef> Items { get; }
    public event Action<RequestDef>? RequestOpened;

    RequestDef? selected;
    public RequestDef? Selected
    {
        get => selected;
        set { if (Set(ref selected, value) && value != null) RequestOpened?.Invoke(value); }
    }

    public void Add(RequestDef request)
    {
        Items.Insert(0, request);
        while (Items.Count > MaxItems) Items.RemoveAt(Items.Count - 1);
    }
}

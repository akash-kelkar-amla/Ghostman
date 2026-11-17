using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

public partial class HistoryViewModel : ObservableObject
{
    public const int MaxItems = 100;

    public HistoryViewModel(ObservableCollection<RequestDef> items) => Items = items;

    public ObservableCollection<RequestDef> Items { get; }
    public event Action<RequestDef>? RequestOpened;

    [ObservableProperty]
    RequestDef? selected;

    partial void OnSelectedChanged(RequestDef? value)
    {
        if (value != null) RequestOpened?.Invoke(value);
    }

    public void Add(RequestDef request)
    {
        Items.Insert(0, request);
        while (Items.Count > MaxItems) Items.RemoveAt(Items.Count - 1);
    }
}

using System.Collections.ObjectModel;
using Ghostman.Mvvm;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

public class EnvironmentsViewModel : ObservableObject
{
    string newName = "";
    EnvironmentSet? selected, editing;

    public EnvironmentsViewModel(ObservableCollection<EnvironmentSet> items, string activeName)
    {
        Items = items;
        selected = items.FirstOrDefault(e => e.Name == activeName);
        AddCommand = new(Add);
        RemoveCommand = new(() => { if (Editing != null) Items.Remove(Editing); });
        EditCommand = new(() => EditRequested?.Invoke());
        Items.CollectionChanged += (_, _) =>
        {
            if (Selected != null && !Items.Contains(Selected)) Selected = null;
            if (Editing != null && !Items.Contains(Editing)) Editing = null;
        };
    }

    public ObservableCollection<EnvironmentSet> Items { get; }
    /// <summary>The active environment used when sending.</summary>
    public EnvironmentSet? Selected { get => selected; set => Set(ref selected, value); }
    /// <summary>The environment being edited in the dialog; independent of the active one.</summary>
    public EnvironmentSet? Editing { get => editing; set => Set(ref editing, value); }
    public string NewName { get => newName; set => Set(ref newName, value); }
    public RelayCommand AddCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand EditCommand { get; }

    /// <summary>The view subscribes and shows the editor dialog.</summary>
    public event Action? EditRequested;

    void Add()
    {
        if (NewName.Trim() == "") return;
        var env = new EnvironmentSet { Name = NewName.Trim() };
        Items.Add(env);
        Editing = env;
        NewName = "";
    }
}

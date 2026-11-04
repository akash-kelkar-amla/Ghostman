using System.Collections.ObjectModel;

namespace Ghostman.Core.Models;

public class AppData
{
    public ObservableCollection<Collection> Collections { get; set; } = new();
    public ObservableCollection<EnvironmentSet> Envs { get; set; } = new();
    public ObservableCollection<RequestDef> History { get; set; } = new();
    public string ActiveEnv { get; set; } = "";
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public UiState Ui { get; set; } = new();
    public RequestSettings Settings { get; set; } = new();
}

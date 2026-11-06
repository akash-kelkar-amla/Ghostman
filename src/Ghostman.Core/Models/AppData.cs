using System.Collections.ObjectModel;

namespace Ghostman.Core.Models;

public class AppData
{
    public ObservableCollection<Collection> Collections { get; set; } = new();
    public ObservableCollection<EnvironmentSet> Envs { get; set; } = new();
    /// <summary>Variables every request can use; the environment and the collection win over them (ADR 0024).</summary>
    public ObservableCollection<Variable> Globals { get; set; } = new();
    public ObservableCollection<RequestDef> History { get; set; } = new();
    public string ActiveEnv { get; set; } = "";
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public UiState Ui { get; set; } = new();
    public RequestSettings Settings { get; set; } = new();
}

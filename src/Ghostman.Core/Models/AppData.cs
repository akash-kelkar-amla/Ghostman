using System.Collections.ObjectModel;

namespace Ghostman.Core.Models;

public class AppData
{
    /// <summary>Which shape this data is in; any change to what is saved raises it (ADR 0028).</summary>
    public int SchemaVersion { get; set; } = Storage.DataMigrations.Current;
    public ObservableCollection<Collection> Collections { get; set; } = new();
    public ObservableCollection<EnvironmentSet> Envs { get; set; } = new();
    /// <summary>Variables every request can use; the environment and the collection win over them (ADR 0024).</summary>
    public ObservableCollection<Variable> Globals { get; set; } = new();
    public ObservableCollection<RequestDef> History { get; set; } = new();
    /// <summary>Id of the environment in use; null when none is (ADR 0029).</summary>
    public string? ActiveEnvId { get; set; }
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public UiState Ui { get; set; } = new();
    public RequestSettings Settings { get; set; } = new();
}

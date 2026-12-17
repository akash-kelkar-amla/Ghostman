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
    /// <summary>Id of the environment marked as default; pre-selected on startup when set (null when none).</summary>
    public string? DefaultEnvId { get; set; }
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public UiState Ui { get; set; } = new();
    public RequestSettings Settings { get; set; } = new();

    /// <summary>Server scope id of the personal cloud workspace (null = local only) (ADR 0054).</summary>
    public string? WorkspaceId { get; set; }

    /// <summary>Server revision of the personal cloud workspace (ADR 0054).</summary>
    public long WorkspaceRevision { get; set; }

    /// <summary>Pending deletes for the personal workspace (ADR 0054).</summary>
    public List<DeletedRequest> PendingDeletes { get; set; } = new();

    /// <summary>Pending push for the personal workspace (ADR 0054).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PendingPush? PendingPush { get; set; }

    /// <summary>Server revision of global variables in personal workspace (ADR 0055).</summary>
    public long GlobalsRevision { get; set; }

    /// <summary>Content hash of global variables at the last sync (ADR 0055).</summary>
    public string GlobalsSyncedHash { get; set; } = "";
}

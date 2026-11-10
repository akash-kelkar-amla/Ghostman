using System.ComponentModel;

namespace Ghostman.Core.Models;

/// <summary>
/// A named response kept with a saved request. Round-trips through JSON; the only model with change
/// notification, so a rename shows up in lists that display the name.
/// </summary>
public class SavedResponse : INotifyPropertyChanged
{
    string name = "";

    /// <summary>Stays the same through renames and reordering; a copy gets a new one (ADR 0029).</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name
    {
        get => name;
        set
        {
            if (name == value) return;
            name = value;
            PropertyChanged?.Invoke(this, new(nameof(Name)));
        }
    }

    public int Status { get; set; }
    public string Reason { get; set; } = "";
    public long ElapsedMs { get; set; }
    public long SizeBytes { get; set; }
    public string Headers { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime SavedAt { get; set; }

    public override string ToString() => Name;
}

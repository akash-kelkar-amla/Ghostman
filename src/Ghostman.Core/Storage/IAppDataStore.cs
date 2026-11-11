using Ghostman.Core.Models;

namespace Ghostman.Core.Storage;

public interface IAppDataStore
{
    AppData Load();
    void Save(AppData data);

    /// <summary>Set by <see cref="Load"/> when the user must be told something about their data (e.g. an unreadable file was set aside).</summary>
    string? Warning => null;

    /// <summary>Set by <see cref="Load"/> when there is something the user should know that is not a problem (e.g. where plain-text secrets are still kept after an upgrade).</summary>
    string? Notice => null;

    /// <summary>Set by <see cref="Load"/> when the file is deliberately left as it is: every <see cref="Save"/> will be refused, and <see cref="Warning"/> has told the user why.</summary>
    bool ReadOnly => false;
}

using Ghostman.Core.Models;

namespace Ghostman.Core.Storage;

public interface IAppDataStore
{
    AppData Load();
    void Save(AppData data);

    /// <summary>Set by <see cref="Load"/> when the user must be told something about their data (e.g. an unreadable file was set aside).</summary>
    string? Warning => null;
}

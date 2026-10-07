using Ghostman.Core.Models;

namespace Ghostman.Core.Storage;

public interface IAppDataStore
{
    AppData Load();
    void Save(AppData data);
}

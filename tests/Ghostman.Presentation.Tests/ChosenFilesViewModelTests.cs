using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>ADR 0084: a file picked through the app's pickers is recorded as chosen, so its request uploads it.</summary>
public class ChosenFilesViewModelTests
{
    class MemoryStore(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    static MainViewModel Vm() => new(new MemoryStore(new AppData()), new RequestExecutor(new HttpClient()));

    static RequestEditorViewModel Editor(MainViewModel vm) => vm.Tabs.Selected!.Editor;

    [Fact]
    public async Task Picking_a_binary_file_records_it_as_chosen()
    {
        var vm = Vm();
        var path = Path.GetFullPath("picked.bin");
        vm.AskBinaryFilePathAsync = () => Task.FromResult<string?>(path);

        await Editor(vm).BrowseBinaryFileCommand.ExecuteAsync(null);

        Assert.Equal(path, Editor(vm).BinaryFilePath);
        Assert.Contains(path, vm.Settings.ChosenFiles);
    }

    [Fact]
    public async Task A_cancelled_pick_records_nothing()
    {
        var vm = Vm();
        vm.AskBinaryFilePathAsync = () => Task.FromResult<string?>(null);

        await Editor(vm).BrowseBinaryFileCommand.ExecuteAsync(null);

        Assert.Empty(vm.Settings.ChosenFiles);
    }
}

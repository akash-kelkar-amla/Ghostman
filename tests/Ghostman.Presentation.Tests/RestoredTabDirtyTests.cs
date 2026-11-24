using Ghostman.Core.Http;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Presentation.Tests;

/// <summary>A restored tab is unsaved only if it holds edits: a blank never-saved tab is clean after a restart.</summary>
public class RestoredTabDirtyTests
{
    static MainViewModel Open(string path) => new(new JsonAppDataStore(path, DeviceKeys.None), new RequestExecutor());

    [Fact]
    public void A_blank_never_saved_tab_is_clean_after_a_restart_and_one_with_a_url_is_not()
    {
        var path = Path.Combine(Path.GetTempPath(), "ghostman-presentation-tests", Guid.NewGuid().ToString("N"), "data.json");
        var vm = Open(path);
        vm.Editor.Url = "https://typed.example";   // first tab: never saved, has an edit
        vm.Tabs.NewCommand.Execute(null);           // second tab: blank
        Assert.Null(vm.Persist());

        var restored = Open(path).Tabs.Items;

        Assert.Equal(2, restored.Count);
        Assert.True(restored[0].IsDirty);
        Assert.False(restored[1].IsDirty);
    }
}

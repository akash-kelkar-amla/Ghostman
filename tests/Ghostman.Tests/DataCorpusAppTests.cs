using Ghostman.Core.Http;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>The app itself (view models, tab restore, autosave path) starts on a data.json from every past version; see DataCorpusTests.</summary>
public class DataCorpusAppTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-corpus-app-{Guid.NewGuid():N}");

    public DataCorpusAppTests() => Directory.CreateDirectory(dir);
    public void Dispose() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    static string CorpusDir => Path.Combine(AppContext.BaseDirectory, "Corpus");

    public static IEnumerable<object[]> Files() =>
        Directory.GetFiles(CorpusDir, "*.json").Select(f => new object[] { Path.GetFileName(f) }).OrderBy(f => (string)f[0], StringComparer.Ordinal);

    [Fact]
    public void The_corpus_is_there() => Assert.True(Files().Count() >= 15, $"Expected the historical data files in {CorpusDir}.");

    [Theory]
    [MemberData(nameof(Files))]
    public void The_app_starts_on_a_file_from_any_past_version_and_saves_it_again(string name)
    {
        var path = Path.Combine(dir, name);
        File.Copy(Path.Combine(CorpusDir, name), path);

        var vm = new MainViewModel(new JsonAppDataStore(path, TestKeys.Fixed), new RequestExecutor(new HttpClient()));

        Assert.NotEmpty(vm.Collections.Items);
        Assert.NotEmpty(vm.Collections.Items[0].Requests);
        Assert.NotEmpty(vm.Tabs.Items);                        // restored tabs, or the one blank tab an older file gets
        Assert.NotNull(vm.Tabs.Selected);
        vm.Persist();

        var reopened = new JsonAppDataStore(path, TestKeys.Fixed);
        var data = reopened.Load();
        Assert.Null(reopened.Warning);
        Assert.Equal(vm.Collections.Items.Count, data.Collections.Count);
        Assert.Equal(vm.Tabs.Items.Count, data.Ui.Tabs.Count);
    }
}

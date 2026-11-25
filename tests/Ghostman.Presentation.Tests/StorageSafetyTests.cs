using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

// ADR 0022: atomic save, unreadable file kept, save failures reported instead of thrown.
public class StorageSafetyTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "ghostman-tests-" + Guid.NewGuid());
    string FilePath => Path.Combine(dir, "data.json");

    public StorageSafetyTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        AllowSaving();
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var f in Directory.GetFiles(dir)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, true);
    }

    static AppData WithCollection(string name) => new() { Collections = { new Collection { Name = name } } };

    /// <summary>
    /// Makes the next save fail, the way it fails for a real user on this system. Windows: the data file is read-only.
    /// macOS and Linux: a read-only file does not stop a save there (the file is replaced, not written into), so a
    /// folder is put where the save's temporary file must go.
    /// </summary>
    void BlockSaving()
    {
        if (OperatingSystem.IsWindows()) File.SetAttributes(FilePath, FileAttributes.ReadOnly);
        else Directory.CreateDirectory(FilePath + ".tmp");
    }

    void AllowSaving()
    {
        if (OperatingSystem.IsWindows()) { if (File.Exists(FilePath)) File.SetAttributes(FilePath, FileAttributes.Normal); }
        else if (Directory.Exists(FilePath + ".tmp")) Directory.Delete(FilePath + ".tmp");
    }

    [Fact]
    public void Corrupt_file_is_kept_as_a_backup_and_the_user_is_warned()
    {
        File.WriteAllText(FilePath, "{ \"Collections\": [ { \"Name\": \"Precious");
        var store = new JsonAppDataStore(FilePath, TestKeys.Fixed);

        var data = store.Load();

        Assert.Empty(data.Collections);
        var backup = Assert.Single(Directory.GetFiles(dir, "data.json.*.corrupt"));
        Assert.Contains("Precious", File.ReadAllText(backup));
        Assert.Contains(backup, store.Warning);
    }

    [Fact]
    public void Saving_after_a_corrupt_load_does_not_touch_the_backup()
    {
        File.WriteAllText(FilePath, "{ broken");
        var store = new JsonAppDataStore(FilePath, TestKeys.Fixed);
        store.Load();

        store.Save(WithCollection("new"));

        Assert.Equal("{ broken", File.ReadAllText(Assert.Single(Directory.GetFiles(dir, "*.corrupt"))));
        Assert.Equal("new", store.Load().Collections.Single().Name);
    }

    [Fact]
    public void Unreadable_file_that_cannot_be_set_aside_is_never_overwritten()
    {
        File.WriteAllText(FilePath, "{ broken");
        var store = new JsonAppDataStore(FilePath, TestKeys.Fixed);

        if (OperatingSystem.IsWindows())
        {
            using var locked = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None); // can be neither read nor moved
            store.Load();
        }
        else
        {
            // A lock does not stop a rename on macOS and Linux; a folder that cannot be written does. (Not when run as root.)
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            store.Load();
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.NotNull(store.Warning);
        Assert.Throws<IOException>(() => store.Save(WithCollection("new")));
        Assert.Equal("{ broken", File.ReadAllText(FilePath));
    }

    [Fact]
    public void Missing_file_starts_fresh_without_a_warning()
    {
        var store = new JsonAppDataStore(FilePath, TestKeys.Fixed);
        store.Load();
        Assert.Null(store.Warning);
    }

    [Fact]
    public void Failed_save_leaves_the_old_file_intact_and_no_temp_file()
    {
        var store = new JsonAppDataStore(FilePath, TestKeys.Fixed);
        store.Save(WithCollection("old"));
        BlockSaving();

        Assert.Throws<UnauthorizedAccessException>(() => store.Save(WithCollection("new")));
        AllowSaving();

        Assert.Equal("old", new JsonAppDataStore(FilePath, TestKeys.Fixed).Load().Collections.Single().Name);
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void Unchanged_data_is_not_written_again()
    {
        var store = new JsonAppDataStore(FilePath, TestKeys.Fixed);
        var data = WithCollection("c");
        store.Save(data);
        BlockSaving(); // a real write would now throw

        store.Save(data);
    }

    MainViewModel Vm(IAppDataStore store) => new(store, new RequestExecutor(new HttpClient()));

    [Fact]
    public void Persist_reports_a_read_only_file_instead_of_throwing()
    {
        File.WriteAllText(FilePath, "{}");
        var vm = Vm(new JsonAppDataStore(FilePath, TestKeys.Fixed));
        BlockSaving();

        var error = vm.Persist();

        Assert.StartsWith("Could not save your data", error);
    }

    [Fact]
    public void AutoSave_reports_a_failure_once_and_again_after_a_recovery()
    {
        File.WriteAllText(FilePath, "{}");
        var vm = Vm(new JsonAppDataStore(FilePath, TestKeys.Fixed));
        BlockSaving();
        var shown = 0;
        vm.ShowSaveError = _ => shown++;

        vm.AutoSave();
        vm.AutoSave();
        Assert.Equal(1, shown);

        AllowSaving();
        vm.AutoSave();
        vm.Collections.Create("changed"); // next save writes again
        BlockSaving();
        vm.AutoSave();
        Assert.Equal(2, shown);
    }

    [Fact]
    public void Autosave_writes_current_tab_edits_to_disk()
    {
        var vm = Vm(new JsonAppDataStore(FilePath, TestKeys.Fixed));
        vm.Editor.Url = "http://example.test/autosaved";

        vm.AutoSave();

        Assert.Equal("http://example.test/autosaved", new JsonAppDataStore(FilePath, TestKeys.Fixed).Load().Ui.Tabs.Single().Request.Url);
    }

    // ADR 0028: a file from a newer version is left alone on purpose, and the start-up warning has said so.
    [Fact]
    public void AutoSave_says_nothing_when_the_file_is_deliberately_left_alone_but_closing_still_reports_it()
    {
        File.WriteAllText(FilePath, $$"""{"SchemaVersion":{{DataMigrations.Current + 1}}}""");
        var vm = Vm(new JsonAppDataStore(FilePath, TestKeys.Fixed));
        var shown = 0;
        vm.ShowSaveError = _ => shown++;
        vm.Collections.Create("typed after the warning");

        vm.AutoSave();
        vm.AutoSave();

        Assert.Contains("newer version", vm.StartupWarning);
        Assert.Equal(0, shown);                                              // no "will keep trying": it will not
        Assert.Equal(MainViewModel.ReadOnlyChangesLost, vm.Persist());       // what the close question is built on: why, not "could not save"
        Assert.Equal($$"""{"SchemaVersion":{{DataMigrations.Current + 1}}}""", File.ReadAllText(FilePath));
    }

    // #186: nothing was changed, so there is nothing to lose: closing does not ask (window placement is not work).
    [Fact]
    public void Closing_a_newer_file_that_was_not_changed_asks_nothing_and_leaves_the_file_alone()
    {
        var newer = $$"""{"SchemaVersion":{{DataMigrations.Current + 1}},"Collections":[]}""";
        File.WriteAllText(FilePath, newer);
        var vm = Vm(new JsonAppDataStore(FilePath, TestKeys.Fixed));

        vm.Window = new() { Left = 10, Top = 20, Width = 900, Height = 700 };   // what every close records first

        Assert.Null(vm.Persist());
        Assert.Equal(newer, File.ReadAllText(FilePath));

        vm.Editor.Url = "https://typed.example";                                // an edit in a tab is work
        Assert.Equal(MainViewModel.ReadOnlyChangesLost, vm.Persist());
        Assert.Equal(newer, File.ReadAllText(FilePath));
    }

    [Fact]
    public void Backup_creates_a_backup_copy_with_reason_tag_and_timestamp()
    {
        var store = new JsonAppDataStore(FilePath, TestKeys.Fixed);
        store.Save(WithCollection("Important API"));
        Assert.True(File.Exists(FilePath));

        var backupPath = store.Backup("first-sync");

        Assert.NotNull(backupPath);
        Assert.True(File.Exists(backupPath));
        Assert.Contains("first-sync", backupPath);
        Assert.Contains("Important API", File.ReadAllText(backupPath));
    }
}

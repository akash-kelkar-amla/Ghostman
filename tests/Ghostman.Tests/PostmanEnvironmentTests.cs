using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class PostmanEnvironmentTests : IDisposable
{
    const string Sample = """
    { "id": "1", "name": "Staging", "values": [
        { "key": "host", "value": "http://s.test", "type": "default", "enabled": true },
        { "key": "token", "value": "abc", "type": "secret", "enabled": false },
        { "key": "", "value": "ignored" } ] }
    """;

    readonly string dir = Directory.CreateTempSubdirectory("ghostman-env").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    string Write(string name, string text)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Import_reads_name_variables_and_enabled_flags_skipping_blank_keys()
    {
        var env = PostmanEnvironment.Import(Sample);

        Assert.Equal("Staging", env.Name);
        Assert.Equal([("host", "http://s.test", true), ("token", "abc", false)], env.Vars.Select(v => (v.Key, v.Value, v.Enabled)));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "info": {}, "item": [] }""")]   // a collection, not an environment
    public void Import_rejects_other_files(string json) => Assert.Throws<PostmanFormatException>(() => PostmanEnvironment.Import(json));

    [Fact]
    public void Variable_values_given_as_numbers_booleans_or_current_initial_values_are_kept()
    {
        const string json = """
        { "name": "E", "values": [
            { "key": "port", "value": 8080 }, { "key": "on", "value": true },
            { "key": "cur", "value": "", "currentValue": "c" }, { "key": "ini", "initialValue": "i" } ] }
        """;

        Assert.Equal(["8080", "true", "c", "i"], PostmanEnvironment.Import(json).Vars.Select(v => v.Value));
    }

    [Fact]
    public void Export_then_import_round_trips()
    {
        var env = new EnvironmentSet { Name = "Dev", Vars = { new Variable { Key = "a", Value = "é \"q\"" }, new Variable { Key = "b", Value = "2", Enabled = false } } };

        var back = PostmanEnvironment.Import(PostmanEnvironment.Export(env));

        Assert.Equal("Dev", back.Name);
        Assert.Equal(env.Vars.Select(v => (v.Key, v.Value, v.Enabled)), back.Vars.Select(v => (v.Key, v.Value, v.Enabled)));
    }

    [Fact]
    public void View_model_import_never_merges_with_an_existing_name_and_opens_it()
    {
        var vm = new EnvironmentsViewModel(new ObservableCollection<EnvironmentSet> { new() { Name = "Staging" } }, "");
        vm.AskImportPath = () => Write("e.json", Sample);

        vm.ImportCommand.Execute(null);

        Assert.Equal(["Staging", "Staging (2)"], vm.Items.Select(e => e.Name));
        Assert.Same(vm.Items[1], vm.Editing);
        Assert.StartsWith("Imported \"Staging (2)\" (2 variables)", vm.Notice);
    }

    [Fact]
    public void View_model_import_reports_a_bad_file_and_cancel_changes_nothing()
    {
        var vm = new EnvironmentsViewModel(new(), "");
        vm.AskImportPath = () => Write("bad.json", "{}");
        vm.ImportCommand.Execute(null);
        Assert.StartsWith("Import failed", vm.Notice);

        vm.AskImportPath = () => null;
        vm.ImportCommand.Execute(null);
        Assert.Empty(vm.Items);
    }

    [Fact]
    public void View_model_export_writes_the_edited_environment()
    {
        var env = new EnvironmentSet { Name = "a/b", Vars = { new Variable { Key = "k", Value = "v" } } };
        var vm = new EnvironmentsViewModel(new() { env }, "") { Editing = env };
        string? suggested = null;
        var path = Path.Combine(dir, "out.json");
        vm.AskExportPath = s => { suggested = s; return path; };

        vm.ExportCommand.Execute(null);

        Assert.Equal("a_b.postman_environment.json", suggested);
        Assert.Equal("a/b", PostmanEnvironment.Import(File.ReadAllText(path)).Name);
    }

    [Fact]
    public void Importing_a_collection_with_variables_keeps_them_on_the_collection()   // ADR 0024
    {
        var data = new AppData();
        var vm = new MainViewModel(new MemStore(data), new Ghostman.Core.Http.RequestExecutor(new HttpClient()));
        vm.Collections.AskImportPath = () => Write("c.json", """
            { "info": { "name": "Shop" }, "variable": [ { "key": "u", "value": "x" } ], "item": [] }
            """);

        vm.Collections.ImportCommand.Execute(null);

        Assert.Empty(vm.Environments.Items);
        Assert.Equal("x", Assert.Single(Assert.Single(vm.Collections.Items).Variables).Value);
        Assert.Contains("1 collection variables", vm.Collections.Notice);
    }

    class MemStore(AppData data) : Ghostman.Core.Storage.IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }
}

public class EnvironmentDialogTests
{
    [Fact]
    public void Dialog_shows_variables_with_import_export_buttons_and_the_notice() => UiHarness.OnSta(() =>
    {
        var env = new Ghostman.Core.Models.EnvironmentSet { Name = "e", Vars = { new() { Key = "k", Value = "v" } } };
        var vm = new Ghostman.ViewModels.EnvironmentsViewModel(new() { env }, "") { Editing = env };
        vm.AskImportPath = () => null;
        var dialog = new Ghostman.Views.EnvironmentDialog(vm) { WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -30000, ShowInTaskbar = false };
        dialog.Show();
        try
        {
            UiHarness.Pump(dialog);
            var grid = (System.Windows.Controls.DataGrid)((Ghostman.Views.VariablesGrid)dialog.FindName("VarGrid")).FindName("Grid");
            Assert.Equal(1, grid.Items.OfType<object>().Count(i => i is Ghostman.Core.Models.Variable));
            Assert.Contains(grid.Columns, c => (string)c.Header == "Secret");
            var import = (System.Windows.Controls.Button)dialog.FindName("ImportEnvButton");
            var export = (System.Windows.Controls.Button)dialog.FindName("ExportEnvButton");
            Assert.True(import.IsEnabled && export.IsEnabled && import.ActualWidth > 0 && export.ActualWidth > 0);
        }
        finally { dialog.Close(); }
    });
}

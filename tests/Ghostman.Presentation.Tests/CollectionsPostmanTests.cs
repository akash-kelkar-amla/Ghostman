using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class CollectionsPostmanTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "ghostman-postman-" + Guid.NewGuid());
    public CollectionsPostmanTests() => Directory.CreateDirectory(dir);
    public void Dispose() => Directory.Delete(dir, true);

    string Write(string name, string content)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    static CollectionsViewModel Vm(params string[] names) =>
        new(new ObservableCollection<Collection>(names.Select(n => new Collection { Name = n })));

    const string TwoRequests = """
    { "info": { "name": "Shop" }, "item": [
      { "name": "a", "request": { "method": "GET", "url": "http://x/a" } },
      { "name": "b", "request": { "method": "POST", "url": "http://x/b", "body": { "mode": "unknown" } } } ] }
    """;

    [Fact]
    public void Import_adds_the_collection_selects_it_and_reports_counts_and_warnings()
    {
        var vm = Vm();
        vm.AskImportPath = () => Task.FromResult<string?>(Write("shop.json", TwoRequests));

        vm.ImportCommand.Execute(null);

        var c = vm.Items.Single();
        Assert.Equal("Shop", c.Name);
        Assert.Equal(2, c.Requests.Count);
        Assert.Same(c, vm.Current);
        Assert.StartsWith("Imported \"Shop\" (2 requests).", vm.Notice);
        Assert.Contains("Skipped:", vm.Notice);
    }

    [Fact]
    public void Import_never_merges_into_or_hides_a_collection_with_the_same_name()
    {
        var vm = Vm("Shop", "Shop (2)");
        vm.AskImportPath = () => Task.FromResult<string?>(Write("shop.json", TwoRequests));

        vm.ImportCommand.Execute(null);

        Assert.Equal(["Shop", "Shop (2)", "Shop (3)"], vm.Items.Select(c => c.Name));
        Assert.Empty(vm.Items[0].Requests);
    }

    [Fact]
    public void Import_cancel_changes_nothing()
    {
        var vm = Vm();
        vm.AskImportPath = () => Task.FromResult<string?>(null);

        vm.ImportCommand.Execute(null);

        Assert.Empty(vm.Items);
        Assert.Equal("", vm.Notice);
    }

    [Fact]
    public void Import_of_a_bad_or_missing_file_reports_failure_and_adds_nothing()
    {
        var vm = Vm();

        vm.AskImportPath = () => Task.FromResult<string?>(Write("bad.json", "not json"));
        vm.ImportCommand.Execute(null);
        Assert.StartsWith("Import failed:", vm.Notice);

        vm.AskImportPath = () => Task.FromResult<string?>(Path.Combine(dir, "missing.json"));
        vm.ImportCommand.Execute(null);
        Assert.StartsWith("Import failed:", vm.Notice);

        Assert.Empty(vm.Items);
    }

    [Fact]
    public void Export_writes_the_current_collection_and_suggests_a_safe_file_name()
    {
        var vm = Vm("My: API/v2");
        var col = vm.Items[0];
        col.Requests.Add(new RequestDef { Name = "r", Url = "http://x" });
        vm.OnSelectionChanged(col);
        var path = Path.Combine(dir, "out.json");
        string? suggested = null;
        vm.AskExportPath = s => { suggested = s; return Task.FromResult<string?>(path); };

        vm.ExportCommand.Execute(null);

        Assert.Equal("My_ API_v2.postman_collection.json", suggested);
        Assert.Equal("r", PostmanImporter.Import(File.ReadAllText(path)).Collection.Requests.Single().Name);
        Assert.StartsWith("Exported \"My: API/v2\"", vm.Notice);
    }

    [Fact]
    public void Export_leaves_out_gRPC_requests_and_says_so()
    {
        var vm = Vm("Mixed");
        var col = vm.Items[0];
        col.Requests.Add(new RequestDef { Name = "http", Url = "http://x" });
        col.Requests.Add(new RequestDef { Name = "grpc", Kind = RequestKind.Grpc, Url = "localhost:5001" });
        vm.OnSelectionChanged(col);
        var path = Path.Combine(dir, "mixed.json");
        vm.AskExportPath = _ => Task.FromResult<string?>(path);

        vm.ExportCommand.Execute(null);

        Assert.Equal("http", PostmanImporter.Import(File.ReadAllText(path)).Collection.Requests.Single().Name);
        Assert.EndsWith("Left out 1 gRPC request: Postman v2.1 has no gRPC form.", vm.Notice);
    }

    [Fact]
    public void Export_uses_the_parent_collection_when_a_request_is_selected()
    {
        var vm = Vm("a", "b");
        var request = new RequestDef { Name = "r" };
        vm.Items[1].Requests.Add(request);
        vm.OnSelectionChanged(request);
        var path = Path.Combine(dir, "out.json");
        vm.AskExportPath = _ => Task.FromResult<string?>(path);

        vm.ExportCommand.Execute(null);

        Assert.Equal("b", PostmanImporter.Import(File.ReadAllText(path)).Collection.Name);
    }

    [Fact]
    public void Export_without_a_selected_collection_says_so_and_does_not_ask()
    {
        var vm = Vm("a");
        var asked = false;
        vm.AskExportPath = _ => { asked = true; return Task.FromResult<string?>(null); };

        vm.ExportCommand.Execute(null);

        Assert.False(asked);
        Assert.Equal("Select a collection to export.", vm.Notice);
    }

    [Fact]
    public void Export_cancel_and_write_failure_are_handled()
    {
        var vm = Vm("a");
        vm.OnSelectionChanged(vm.Items[0]);

        vm.AskExportPath = _ => Task.FromResult<string?>(null);
        vm.ExportCommand.Execute(null);
        Assert.Equal("", vm.Notice);

        vm.AskExportPath = _ => Task.FromResult<string?>(Path.Combine(dir, "no-such-dir", "f.json"));
        vm.ExportCommand.Execute(null);
        Assert.StartsWith("Export failed:", vm.Notice);
    }

    [Fact]
    public void Exporting_then_importing_in_the_app_keeps_the_requests()
    {
        var vm = Vm("src");
        vm.Items[0].Requests.Add(new RequestDef { Name = "r", Method = "PUT", Url = "http://x/{{id}}", Body = "{}" });
        vm.OnSelectionChanged(vm.Items[0]);
        var path = Path.Combine(dir, "rt.json");
        vm.AskExportPath = _ => Task.FromResult<string?>(path);
        vm.AskImportPath = () => Task.FromResult<string?>(path);

        vm.ExportCommand.Execute(null);
        vm.ImportCommand.Execute(null);

        var copy = vm.Items[1];
        Assert.Equal("src (2)", copy.Name);
        Assert.Equal(("PUT", "http://x/{{id}}", "{}"), (copy.Requests[0].Method, copy.Requests[0].Url, copy.Requests[0].Body));
    }

    [Fact]
    public void Export_command_with_target_parameter_exports_target()
    {
        var vm = Vm("a", "b");
        var colB = vm.Items[1];
        vm.OnSelectionChanged(vm.Items[0]);

        string? suggested = null;
        vm.AskExportPath = s =>
        {
            suggested = s;
            return Task.FromResult<string?>(null);
        };

        vm.ExportCommand.Execute(colB);

        Assert.Equal("b.postman_collection.json", suggested);
    }
}

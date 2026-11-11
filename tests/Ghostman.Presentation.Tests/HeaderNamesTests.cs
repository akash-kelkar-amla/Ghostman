using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class HeaderNamesTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Suggest_blank_input_offers_nothing(string typed) =>
        Assert.Empty(HeaderNames.Suggest(typed, ["X-Tenant"]));

    [Fact]
    public void Suggest_puts_starts_with_matches_before_contains_matches_case_insensitively()
    {
        var names = HeaderNames.Suggest("type", []).ToList();

        Assert.Contains("Content-Type", names);
        Assert.DoesNotContain("Accept", names);

        var withUsed = HeaderNames.Suggest("TYPE", ["Content-Type", "Type-Hint"]).ToList();
        Assert.Equal("Type-Hint", withUsed[0]);                    // starts with beats contains, even for a used name
        Assert.True(withUsed.IndexOf("Content-Type") > 0);
    }

    [Fact]
    public void Suggest_offers_used_names_first_and_merges_them_with_common_ones_without_duplicates()
    {
        var names = HeaderNames.Suggest("x-", ["X-Tenant-Id", "x-request-id", " ", "{{hdr}}"]);

        Assert.Equal("X-Tenant-Id", names[0]);
        Assert.Single(names, n => n.Equals("X-Request-ID", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("{{hdr}}", names);
    }

    [Fact]
    public void Suggest_leaves_out_the_typed_name_itself()
    {
        Assert.Empty(HeaderNames.Suggest("content-type", []));
        Assert.Contains("Accept-Encoding", HeaderNames.Suggest("Accept", []));
        Assert.DoesNotContain("Accept", HeaderNames.Suggest("Accept", []));
    }

    [Fact]
    public void MainViewModel_HeaderNames_offers_names_from_open_tabs_and_saved_requests()
    {
        var saved = new RequestDef { Name = "s" };
        saved.Headers.Add(new KeyValue { Key = "X-Saved-Header" });
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "c", Requests = { saved } });
        var vm = new MainViewModel(new MemStore(data), new RequestExecutor(new HttpClient()));
        vm.Editor.Headers.Add(new KeyValue { Key = "X-Open-Header" });

        var names = vm.HeaderNames("x-");

        Assert.Contains("X-Saved-Header", names);
        Assert.Contains("X-Open-Header", names);
    }
}

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text.Json;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.Tests;

public class QueryParamsTests
{
    [Theory]
    [InlineData("", "", null, "")]
    [InlineData("http://x.test/a", "http://x.test/a", null, "")]
    [InlineData("http://x.test/a?", "http://x.test/a", "", "")]
    [InlineData("http://x.test/a?a=1&b=2", "http://x.test/a", "a=1&b=2", "")]
    [InlineData("http://x.test/a#sec", "http://x.test/a", null, "#sec")]
    [InlineData("http://x.test/a?a=1#sec", "http://x.test/a", "a=1", "#sec")]
    [InlineData("http://x.test/a#sec?not=query", "http://x.test/a", null, "#sec?not=query")]
    [InlineData("?a=1", "", "a=1", "")]
    public void SplitUrl_separates_base_query_and_fragment(string url, string expectedBase, string? expectedQuery, string expectedFragment)
    {
        var (b, q, f) = QueryParams.SplitUrl(url);
        Assert.Equal((expectedBase, expectedQuery, expectedFragment), (b, q, f));
    }

    [Fact]
    public void Parse_handles_pairs_empty_segments_flags_and_equals_in_value()
    {
        Assert.Empty(QueryParams.Parse(null));
        Assert.Empty(QueryParams.Parse(""));

        var parsed = QueryParams.Parse("a=1&&flag&empty=&eq=x=y&");
        Assert.Equal(
            [("a", "1"), ("flag", ""), ("empty", ""), ("eq", "x=y")],
            parsed);
    }

    [Fact]
    public void ApplyToUrl_replaces_query_with_enabled_params_and_preserves_fragment()
    {
        var rows = new List<KeyValue>
        {
            new("a", "1"),
            new("off", "2", enabled: false),
            new("", "ignored"),
            new("b", "3")
        };

        Assert.Equal("http://x.test/p?a=1&b=3#sec", QueryParams.ApplyToUrl("http://x.test/p?old=0#sec", rows));
        Assert.Equal("http://x.test/p#sec", QueryParams.ApplyToUrl("http://x.test/p?old=0#sec", [new("off", "2", enabled: false)]));
    }

    [Fact]
    public void SyncFromUrl_preserves_disabled_rows_and_matching_descriptions()
    {
        var rows = new ObservableCollection<KeyValue>
        {
            new("a", "1", description: "first"),
            new("secret", "xyz", enabled: false, description: "keep me"),
            new("b", "2", description: "gone")
        };

        QueryParams.SyncFromUrl("http://x.test/p?a=10&c=3", rows);

        Assert.Equal(3, rows.Count);
        Assert.Equal(("a", "10", true, "first"), (rows[0].Key, rows[0].Value, rows[0].Enabled, rows[0].Description));
        Assert.Equal(("c", "3", true, ""), (rows[1].Key, rows[1].Value, rows[1].Enabled, rows[1].Description));
        Assert.Equal(("secret", "xyz", false, "keep me"), (rows[2].Key, rows[2].Value, rows[2].Enabled, rows[2].Description));
    }

    [Fact]
    public void SyncFromUrl_value_only_edit_updates_in_place_without_collection_reset()
    {
        var rows = new ObservableCollection<KeyValue> { new("a", "1"), new("b", "2") };
        var collectionChanges = 0;
        rows.CollectionChanged += (_, _) => collectionChanges++;

        QueryParams.SyncFromUrl("http://x.test/p?a=1&b=20", rows);

        Assert.Equal(0, collectionChanges);
        Assert.Equal("20", rows[1].Value);
    }

    [Fact]
    public void SyncFromUrl_handles_duplicate_keys_in_order()
    {
        var rows = new ObservableCollection<KeyValue>
        {
            new("tag", "one", description: "first tag"),
            new("tag", "two", description: "second tag")
        };

        QueryParams.SyncFromUrl("http://x.test/p?tag=alpha&tag=beta&tag=gamma", rows);

        Assert.Equal(3, rows.Count);
        Assert.Equal(("alpha", "first tag"), (rows[0].Value, rows[0].Description));
        Assert.Equal(("beta", "second tag"), (rows[1].Value, rows[1].Description));
        Assert.Equal(("gamma", ""), (rows[2].Value, rows[2].Description));
    }

    [Fact]
    public void RequestBuilder_does_not_duplicate_synced_query_params()
    {
        var env = new EnvironmentSet { Vars = [new Variable { Key = "q", Value = "a b" }] };
        var r = new RequestDef
        {
            Url = "http://x.test/search?q={{q}}#top",
            Params = [new KeyValue("q", "{{q}}")]
        };

        using var msg = RequestBuilder.Build(r, env);

        Assert.Equal("http://x.test/search?q=a%20b#top", msg.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void PostmanExporter_does_not_duplicate_synced_query_params()
    {
        var req = new RequestDef
        {
            Name = "Search",
            Url = "http://x.test/search?page=2",
            Params = [new KeyValue("page", "2"), new KeyValue("off", "1", enabled: false)]
        };
        var col = new Collection { Name = "C", Requests = [req] };

        var root = JsonDocument.Parse(PostmanExporter.Export(col)).RootElement;
        var raw = root.GetProperty("item")[0].GetProperty("request").GetProperty("url").GetProperty("raw").GetString();

        Assert.Equal("http://x.test/search?page=2", raw);
    }

    // #210: a URL query that the Params grid mirrors but does not format identically must not be sent twice.
    [Theory]
    [InlineData("?flag", "?flag=")]
    [InlineData("?a=1&", "?a=1")]
    [InlineData("?x=1&&y=2", "?x=1&y=2")]
    [InlineData("?a=1&a", "?a=1&a=")]
    [InlineData("?flag&empty=", "?flag=&empty=")]
    public void RequestBuilder_sends_each_synced_param_once(string typed, string sent)
    {
        var r = new RequestDef { Url = "http://x.test/echo" + typed };
        r.Url = QueryParams.ReconcileOnLoad(r.Url, r.Params);   // what the editor does on load / typing

        using var msg = RequestBuilder.Build(r, null);

        Assert.Equal("http://x.test/echo" + sent, msg.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void RequestBuilder_does_not_duplicate_param_value_containing_ampersand()
    {
        var r = new RequestDef { Url = "http://x.test/echo", Params = [new KeyValue("a", "A&B")] };
        r.Url = QueryParams.ApplyToUrl(r.Url, r.Params);

        using var msg = RequestBuilder.Build(r, null);

        Assert.Equal("http://x.test/echo?a=A%26B", msg.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void PostmanExporter_keeps_typed_query_when_params_mirror_it()
    {
        var req = new RequestDef { Name = "Flag", Url = "http://x.test/echo?flag", Params = [new KeyValue("flag", "")] };
        var col = new Collection { Name = "C", Requests = [req] };

        var root = JsonDocument.Parse(PostmanExporter.Export(col)).RootElement;
        var raw = root.GetProperty("item")[0].GetProperty("request").GetProperty("url").GetProperty("raw").GetString();

        Assert.Equal("http://x.test/echo?flag", raw);
    }

    [Fact]
    public void ReconcileOnLoad_does_not_merge_a_query_the_params_already_mirror()
    {
        var rows = new ObservableCollection<KeyValue> { new("flag", "") };

        var url = QueryParams.ReconcileOnLoad("http://x.test/echo?flag", rows);

        Assert.Equal("http://x.test/echo?flag", url);
        Assert.Single(rows);
    }

    // #211: spaces typed after the last query value are not part of it, as Send already trims the URL.
    [Fact]
    public void Trailing_spaces_after_the_query_are_not_sent()
    {
        var r = new RequestDef { Url = "  http://x.test/echo?trim=1   " };
        r.Url = QueryParams.ReconcileOnLoad(r.Url, r.Params);
        QueryParams.SyncFromUrl(r.Url, r.Params);

        Assert.Equal("1", Assert.Single(r.Params).Value);
        using var msg = RequestBuilder.Build(r, null);
        Assert.Equal("http://x.test/echo?trim=1", msg.RequestUri!.AbsoluteUri);
    }
}

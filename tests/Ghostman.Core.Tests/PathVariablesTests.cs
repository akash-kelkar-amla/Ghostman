using System.Collections.ObjectModel;
using System.Text.Json;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.Tests;

/// <summary>Postman-style /:name path variables (ADR 0025).</summary>
public class PathVariablesTests
{
    [Theory]
    [InlineData("{{base}}v2/accounts/:AccountCode", new[] { "AccountCode" })]
    [InlineData("http://h:8080/a/:id/b/:sub-id?x=:notme", new[] { "id", "sub-id" })]   // port and query are not path variables
    [InlineData("http://h/:id/:id", new[] { "id" })]
    [InlineData("http://h/plain", new string[0])]
    public void Names_are_the_colon_segments_of_the_path(string url, string[] expected) =>
        Assert.Equal(expected, PathVariables.Names(url));

    [Fact]
    public void Tokens_mark_filled_segments_as_variables_and_empty_ones_as_missing()
    {
        const string url = "http://h:8080/a/:id/b/:code?x=:q";
        var tokens = PathVariables.Tokens(url, [new KeyValue { Key = "id", Value = "7" }, new KeyValue { Key = "code" }]);

        Assert.Equal([(":id", JsonTokenKind.Variable), (":code", JsonTokenKind.MissingVariable)],
            tokens.Select(t => (url.Substring(t.Start, t.Length), t.Kind)));
    }

    [Fact]
    public void Sync_follows_the_url_and_keeps_typed_values()
    {
        var rows = new ObservableCollection<KeyValue>();
        PathVariables.Sync("http://h/:a/:b", rows);
        rows[1].Value = "two";

        PathVariables.Sync("http://h/:c/:b", rows);

        Assert.Equal(["c", "b"], rows.Select(r => r.Key));
        Assert.Equal("two", rows[1].Value);
    }

    [Fact]
    public void Send_fills_path_variables_escaped_and_resolved_leaving_empty_ones()
    {
        var env = new EnvironmentSet { Vars = [new Variable { Key = "base", Value = "http://h/" }, new Variable { Key = "code", Value = "A B" }] };
        var r = new RequestDef { Url = "{{base}}v2/accounts/:AccountCode/:empty", PathVariables = [new KeyValue { Key = "AccountCode", Value = "{{code}}" }, new KeyValue { Key = "empty" }] };

        using var m = RequestBuilder.Build(r, env);

        Assert.Equal("http://h/v2/accounts/A%20B/:empty", m.RequestUri!.OriginalString);
    }

    [Fact]
    public void Stored_only_when_present_so_old_requests_hash_the_same()
    {
        var plain = new RequestDef { Url = "http://h/x" };
        Assert.DoesNotContain("PathVariables", JsonSerializer.Serialize(plain));

        var withVars = new RequestDef { Url = "http://h/:id", PathVariables = [new KeyValue { Key = "id", Value = "7" }] };
        var back = JsonSerializer.Deserialize<RequestDef>(JsonSerializer.Serialize(withVars))!;
        Assert.Equal("7", Assert.Single(back.PathVariables).Value);
        Assert.Equal("7", Assert.Single(withVars.Clone().PathVariables).Value);
    }

    [Fact]
    public void Postman_url_variable_round_trips()
    {
        var c = new Collection { Name = "C", Requests = [new RequestDef { Name = "r", Url = "{{base}}/accounts/:code", PathVariables = [new KeyValue { Key = "code", Value = "X1" }] }] };

        var json = PostmanExporter.Export(c);
        var back = PostmanImporter.Import(json).Collection.Requests[0];

        Assert.Contains("\"variable\"", json);
        Assert.Equal("{{base}}/accounts/:code", back.Url);
        Assert.Equal(("code", "X1"), (back.PathVariables[0].Key, back.PathVariables[0].Value));
    }
}

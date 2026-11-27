using System.Text.Json;
using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Core.Tests;

public class GraphQLTests
{
    [Fact]
    public async Task RequestBuilder_serializes_graphql_query_and_variables_as_json()
    {
        var env = new EnvironmentSet
        {
            Name = "Test",
            Vars = { new Variable { Key = "userId", Value = "42" } },
        };
        var req = new RequestDef
        {
            Method = "POST",
            Url = "https://api.example.com/graphql",
            BodyType = BodyType.GraphQL,
            GraphQLQuery = "query ($id: Int!) { user(id: $id) { name } }",
            GraphQLVariables = "{\"id\": {{userId}}}",
        };

        using var msg = RequestBuilder.Build(req, env);
        Assert.Equal("application/json", msg.Content!.Headers.ContentType!.MediaType);
        var json = await msg.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("query ($id: Int!) { user(id: $id) { name } }", doc.RootElement.GetProperty("query").GetString());
        Assert.Equal(42, doc.RootElement.GetProperty("variables").GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task RequestBuilder_omits_variables_when_empty()
    {
        var req = new RequestDef
        {
            Method = "POST",
            Url = "https://api.example.com/graphql",
            BodyType = BodyType.GraphQL,
            GraphQLQuery = "{ ping }",
        };

        using var msg = RequestBuilder.Build(req, null);
        var json = await msg.Content!.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("{ ping }", doc.RootElement.GetProperty("query").GetString());
        Assert.False(doc.RootElement.TryGetProperty("variables", out _));
    }

    [Fact]
    public void RequestBuilder_throws_on_invalid_graphql_variables_json()
    {
        var req = new RequestDef
        {
            Method = "POST",
            Url = "https://api.example.com/graphql",
            BodyType = BodyType.GraphQL,
            GraphQLQuery = "{ ping }",
            GraphQLVariables = "{ not json",
        };

        Assert.Throws<InvalidOperationException>(() => RequestBuilder.Build(req, null));
    }

    [Fact]
    public void CodeGenerator_includes_graphql_json_payload()
    {
        var req = new RequestDef
        {
            Method = "POST",
            Url = "https://api.example.com/graphql",
            BodyType = BodyType.GraphQL,
            GraphQLQuery = "{ ping }",
        };

        var curl = CodeGenerator.Generate("cURL", req, null);
        Assert.Contains("application/json", curl);
        Assert.Contains("\"{ ping }\"", curl);
    }

    [Fact]
    public void Non_graphql_request_hash_is_unchanged()
    {
        var a = new RequestDef { Id = "same", Name = "r", Method = "GET", Url = "https://x.test" };
        var b = new RequestDef { Id = "same", Name = "r", Method = "GET", Url = "https://x.test", GraphQLQuery = "", GraphQLVariables = "" };
        Assert.Equal(a.ContentHash(), b.ContentHash());
    }
}

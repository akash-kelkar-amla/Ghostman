using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

public class ResponseSavingTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "ghostman-resp-" + Guid.NewGuid());
    public ResponseSavingTests() => Directory.CreateDirectory(dir);
    public void Dispose() => Directory.Delete(dir, true);

    static ResponseResult Ok(string body) => new(201, "Created", 30, body.Length, "A: b", body, null);

    [Fact]
    public void Saved_form_round_trips_the_response()
    {
        var at = new DateTime(2026, 10, 7, 9, 0, 0, DateTimeKind.Utc);

        var back = ResponseResult.FromSaved(Ok("x").ToSaved(at));

        Assert.Equal(Ok("x"), back);
    }

    [Fact]
    public void Clone_and_json_store_keep_the_saved_response()
    {
        var req = new RequestDef { Name = "r", SavedResponse = Ok("{\"a\":1}").ToSaved(DateTime.UtcNow) };
        Assert.Equal("{\"a\":1}", req.Clone().SavedResponse!.Body);

        var data = new AppData { Collections = { new Collection { Name = "c", Requests = { req } } } };
        var store = new JsonAppDataStore(Path.Combine(dir, "d.json"));
        store.Save(data);

        var loaded = store.Load().Collections[0].Requests[0].SavedResponse!;
        Assert.Equal(201, loaded.Status);
        Assert.Equal("{\"a\":1}", loaded.Body);
    }

    [Fact]
    public void Requests_without_a_saved_response_load_as_null()
    {
        var store = new JsonAppDataStore(Path.Combine(dir, "d.json"));
        store.Save(new AppData { History = { new RequestDef() } });

        Assert.Null(store.Load().History[0].SavedResponse);
    }

    [Theory]
    [InlineData("{\"a\":1}", "response.json")]
    [InlineData("[1,2]", "response.json")]
    [InlineData("plain text", "response.txt")]
    [InlineData("", "response.txt")]
    public void Suggested_name_follows_the_body(string body, string expected) =>
        Assert.Equal(expected, ResponseFile.SuggestedName(Ok(body)));

    [Fact]
    public void Write_puts_the_body_in_the_file()
    {
        var path = Path.Combine(dir, "out.json");

        ResponseFile.Write(path, Ok("{\n  \"a\": 1\n}"));

        Assert.Equal("{\n  \"a\": 1\n}", File.ReadAllText(path));
    }
}

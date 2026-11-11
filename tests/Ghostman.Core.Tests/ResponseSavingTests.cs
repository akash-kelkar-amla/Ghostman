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
        var back = ResponseResult.FromSaved(Ok("x").ToSaved(DateTime.UtcNow));

        Assert.Equal(Ok("x"), back);
    }

    [Fact]
    public void Saved_response_gets_a_default_name_from_status_and_time()
    {
        var saved = Ok("x").ToSaved(DateTime.UtcNow);

        Assert.StartsWith("201 Created - ", saved.Name);
    }

    [Fact]
    public void Renaming_notifies_listeners_once_per_real_change()
    {
        var saved = new SavedResponse { Name = "a" };
        var count = 0;
        saved.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SavedResponse.Name)) count++; };

        saved.Name = "b";
        saved.Name = "b";

        Assert.Equal(1, count);
    }

    [Fact]
    public void Several_saved_responses_and_their_names_survive_the_json_store()
    {
        var req = new RequestDef { Name = "r" };
        req.SavedResponses.Add(Ok("one").ToSaved(DateTime.UtcNow));
        req.SavedResponses.Add(Ok("two").ToSaved(DateTime.UtcNow));
        req.SavedResponses[1].Name = "renamed";
        var data = new AppData { Collections = { new Collection { Name = "c", Requests = { req } } } };
        var store = new JsonAppDataStore(Path.Combine(dir, "d.json"), TestKeys.Fixed);

        store.Save(data);
        var loaded = store.Load().Collections[0].Requests[0].SavedResponses;

        Assert.Equal(["one", "two"], loaded.Select(s => s.Body));
        Assert.Equal("renamed", loaded[1].Name);
    }

    [Fact]
    public void Clone_copies_the_editable_parts_but_not_the_saved_responses()
    {
        var req = new RequestDef { Name = "r", Url = "u" };
        req.SavedResponses.Add(Ok("x").ToSaved(DateTime.UtcNow));

        var copy = req.Clone();

        Assert.Equal("u", copy.Url);
        Assert.Empty(copy.SavedResponses);
        Assert.Single(req.SavedResponses);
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

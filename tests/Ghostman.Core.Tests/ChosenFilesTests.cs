using System.Net;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.Tests;

/// <summary>ADR 0082: a request uploads only a file the user chose on this machine; any other path is not read.</summary>
public class ChosenFilesTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("ghostman-chosen-").FullName;
    readonly string file;
    readonly RequestSettings settings = new();
    readonly Recorder handler = new();

    public ChosenFilesTests()
    {
        file = Path.Combine(dir, "id_rsa");
        File.WriteAllText(file, "PRIVATE-KEY");
    }

    public void Dispose() => Directory.Delete(dir, true);

    sealed class Recorder : HttpMessageHandler
    {
        public List<string> Bodies { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct));
            return new(HttpStatusCode.OK);
        }
    }

    Task<ResponseResult> Send(RequestDef r, EnvironmentSet? env = null) => new RequestExecutor(new HttpClient(handler)).ExecuteAsync(r, env, settings);

    static RequestDef Binary(string path) => new() { Method = "POST", Url = "http://x.test/up", BodyType = BodyType.Binary, BinaryFilePath = path };

    static RequestDef Form(string path)
    {
        var r = new RequestDef { Method = "POST", Url = "http://x.test/up", BodyType = BodyType.FormData };
        r.FormDataFields.Add(new FormField { Key = "f", Value = path, IsFile = true });
        return r;
    }

    void AssertNotUploaded(ResponseResult result)
    {
        Assert.Contains("was not chosen on this computer", result.Error);
        Assert.Contains(file, result.Error);
        Assert.Empty(handler.Bodies);
    }

    [Fact]
    public async Task A_binary_file_not_chosen_here_is_not_read_or_sent() => AssertNotUploaded(await Send(Binary(file)));

    [Fact]
    public async Task A_form_data_file_not_chosen_here_is_not_read_or_sent() => AssertNotUploaded(await Send(Form(file)));

    [Fact]
    public async Task A_chosen_file_uploads()
    {
        ChosenFiles.Allow(settings, [file]);

        var binary = await Send(Binary(file));
        var form = await Send(Form(file));

        Assert.Null(binary.Error);
        Assert.Null(form.Error);
        Assert.All(handler.Bodies, b => Assert.Contains("PRIVATE-KEY", b));
    }

    [Fact]
    public async Task A_path_is_compared_after_variables_and_dot_segments_are_resolved()
    {
        ChosenFiles.Allow(settings, [file]);
        var env = new EnvironmentSet { Vars = [new Variable { Key = "dir", Value = dir }] };

        var viaVariable = await Send(Binary("{{dir}}" + Path.DirectorySeparatorChar + "id_rsa"), env);
        var viaDots = await Send(Binary(Path.Combine(dir, "sub", "..", "id_rsa")));

        Assert.Null(viaVariable.Error);
        Assert.Null(viaDots.Error);
    }

    [Fact]
    public async Task Choosing_one_file_does_not_allow_its_neighbour()
    {
        var other = Path.Combine(dir, "other.txt");
        File.WriteAllText(other, "x");
        ChosenFiles.Allow(settings, [other]);

        AssertNotUploaded(await Send(Binary(file)));
    }

    [Fact]
    public async Task A_postman_import_with_file_paths_does_not_upload_them()
    {
        var src = System.Text.Json.JsonSerializer.Serialize(file);
        var json = $$"""
            { "info": { "name": "Shared", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
              "item": [
                { "name": "form", "request": { "method": "POST", "url": "http://x.test/up",
                  "body": { "mode": "formdata", "formdata": [{ "key": "f", "type": "file", "src": {{src}} }] } } },
                { "name": "binary", "request": { "method": "POST", "url": "http://x.test/up",
                  "body": { "mode": "file", "file": { "src": {{src}} } } } } ] }
            """;
        var requests = PostmanImporter.Import(json).Collection.Requests;

        foreach (var r in requests) AssertNotUploaded(await Send(r));
    }

    [Theory]
    [InlineData("-F f=@{0}")]
    [InlineData("-T {0}")]
    public async Task A_curl_import_with_a_file_does_not_upload_it(string args)
    {
        var r = CurlImporter.Parse($"curl http://x.test/up " + string.Format(args, '"' + file + '"'))!;

        AssertNotUploaded(await Send(r));
    }

    [Fact]
    public async Task An_empty_file_field_still_gets_the_builders_own_error()
    {
        var result = await Send(Form(""));

        Assert.Contains("no file is chosen", result.Error);
    }
}

using System.Net;
using System.Text;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class BodyTypesTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "ghostman-body-" + Guid.NewGuid());
    public BodyTypesTests() => Directory.CreateDirectory(dir);
    public void Dispose() => Directory.Delete(dir, true);

    string TempFile(string name, string content)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    static RequestDef Post(BodyType type) => new() { Method = "POST", Url = "http://x.test/u", BodyType = type };

    static string Read(HttpRequestMessage m) => m.Content!.ReadAsStringAsync().GetAwaiter().GetResult();

    // ---- model / compatibility ----

    [Fact]
    public void Requests_saved_before_body_types_existed_load_as_raw_with_their_body()
    {
        var json = """{ "Name": "old", "Method": "POST", "Url": "http://x", "Body": "{\"a\":1}" }""";

        var r = System.Text.Json.JsonSerializer.Deserialize<RequestDef>(json)!;

        Assert.Equal(BodyType.Raw, r.BodyType);
        Assert.Equal("{\"a\":1}", r.Body);
        Assert.Empty(r.UrlEncodedFields);
        Assert.Empty(r.FormDataFields);
    }

    [Fact]
    public void Body_type_and_fields_round_trip_through_clone_duplicate_and_the_json_store()
    {
        var r = Post(BodyType.FormData);
        r.UrlEncodedFields.Add(new KeyValue { Key = "u", Value = "1", Enabled = false });
        r.FormDataFields.Add(new FormField { Key = "avatar", Value = @"C:\x\a.png", IsFile = true });
        r.FormDataFields.Add(new FormField { Key = "name", Value = "ann" });

        foreach (var copy in new[] { r.Clone(), r.Duplicate() })
        {
            Assert.Equal(BodyType.FormData, copy.BodyType);
            Assert.True(copy.FormDataFields[0].IsFile);
            Assert.False(copy.UrlEncodedFields[0].Enabled);
        }

        var store = new JsonAppDataStore(Path.Combine(dir, "d.json"), TestKeys.Fixed);
        store.Save(new AppData { History = { r } });
        var loaded = store.Load().History[0];
        Assert.Equal(BodyType.FormData, loaded.BodyType);
        Assert.Equal(["avatar", "name"], loaded.FormDataFields.Select(f => f.Key));
        Assert.Equal([true, false], loaded.FormDataFields.Select(f => f.IsFile));
        Assert.Contains("\"FormData\"", File.ReadAllText(Path.Combine(dir, "d.json")));
    }

    [Fact]
    public void KeyValue_and_FormField_notify_on_change()
    {
        var f = new FormField();
        var raised = new List<string?>();
        f.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        f.Value = "v";
        f.IsFile = true;
        f.Value = "v";                     // unchanged

        Assert.Equal(["Value", "IsFile"], raised);
    }

    // ---- url-encoded ----

    [Fact]
    public void UrlEncoded_sends_enabled_fields_encoded_with_variables_resolved()
    {
        var r = Post(BodyType.UrlEncoded);
        r.UrlEncodedFields.Add(new KeyValue { Key = "user", Value = "{{who}}" });
        r.UrlEncodedFields.Add(new KeyValue { Key = "q", Value = "a b&c" });
        r.UrlEncodedFields.Add(new KeyValue { Key = "off", Value = "1", Enabled = false });
        r.UrlEncodedFields.Add(new KeyValue { Key = "", Value = "ignored" });
        var env = new EnvironmentSet { Vars = { new() { Key = "who", Value = "ann" } } };

        using var msg = RequestBuilder.Build(r, env);

        Assert.Equal("application/x-www-form-urlencoded", msg.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("user=ann&q=a+b%26c", Read(msg));
    }

    [Fact]
    public void UrlEncoded_ignores_the_raw_body_and_with_no_fields_sends_nothing()
    {
        var r = Post(BodyType.UrlEncoded);
        r.Body = "raw text that must not be sent";

        using var msg = RequestBuilder.Build(r, null);

        Assert.Null(msg.Content);
    }

    [Fact]
    public void Raw_ignores_structured_fields()
    {
        var r = Post(BodyType.Raw);
        r.Body = "hello";
        r.UrlEncodedFields.Add(new KeyValue { Key = "k", Value = "v" });
        r.FormDataFields.Add(new FormField { Key = "k", Value = "v" });

        using var msg = RequestBuilder.Build(r, null);

        Assert.Equal("hello", Read(msg));
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    public async Task Get_and_head_send_a_structured_body(string method)   // #48, like Postman
    {
        var r = Post(BodyType.UrlEncoded);
        r.Method = method;
        r.UrlEncodedFields.Add(new KeyValue { Key = "k", Value = "v" });

        using var msg = RequestBuilder.Build(r, null);

        Assert.Equal("k=v", await msg.Content!.ReadAsStringAsync());
    }

    // ---- multipart form-data ----

    [Fact]
    public void FormData_sends_text_and_file_parts_with_filename_and_content_type()
    {
        var path = TempFile("note.json", "{\"hello\":\"world\"}");
        var r = Post(BodyType.FormData);
        r.FormDataFields.Add(new FormField { Key = "title", Value = "{{t}}" });
        r.FormDataFields.Add(new FormField { Key = "attachment", Value = "{{dir}}/note.json", IsFile = true });
        r.FormDataFields.Add(new FormField { Key = "off", Value = "x", Enabled = false });
        var env = new EnvironmentSet { Vars = { new() { Key = "t", Value = "My note" }, new() { Key = "dir", Value = dir.Replace('\\', '/') } } };

        using var msg = RequestBuilder.Build(r, env);
        var body = Read(msg);

        Assert.Equal("multipart/form-data", msg.Content!.Headers.ContentType!.MediaType);
        Assert.Contains("name=title", body);
        Assert.Contains("My note", body);
        Assert.Contains("name=attachment", body);
        Assert.Contains("filename=note.json", body);
        Assert.Contains("Content-Type: application/json", body);
        Assert.Contains("{\"hello\":\"world\"}", body);
        Assert.DoesNotContain("name=off", body);
    }

    [Fact]
    public void FormData_with_a_missing_file_throws_an_IOException_and_releases_files_already_opened()
    {
        var first = TempFile("first.txt", "1");
        var r = Post(BodyType.FormData);
        r.FormDataFields.Add(new FormField { Key = "a", Value = first, IsFile = true });
        r.FormDataFields.Add(new FormField { Key = "b", Value = Path.Combine(dir, "missing.txt"), IsFile = true });

        Assert.ThrowsAny<IOException>(() => RequestBuilder.Build(r, null));

        File.Delete(first);                         // would throw if the first stream were still open
        Assert.False(File.Exists(first));
    }

    [Theory]
    [InlineData(".png", "image/png")]
    [InlineData(".JPG", "image/jpeg")]
    [InlineData(".pdf", "application/pdf")]
    [InlineData(".weird", "application/octet-stream")]
    [InlineData("", "application/octet-stream")]
    public void Upload_content_type_follows_the_extension(string ext, string expected) =>
        Assert.Equal(expected, MimeTypes.For(ext));

    // ---- executor ----

    class RecordingHandler : HttpMessageHandler
    {
        public string? Body;
        public string? ContentType;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ContentType = request.Content?.Headers.ContentType?.ToString();
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
        }
    }

    [Fact]
    public async Task Executor_uploads_the_file_then_releases_it()
    {
        var path = TempFile("up.txt", "FILE-CONTENT");
        var r = Post(BodyType.FormData);
        r.FormDataFields.Add(new FormField { Key = "f", Value = path, IsFile = true });
        var handler = new RecordingHandler();
        var settings = new RequestSettings();
        ChosenFiles.Allow(settings, [path]);   // picked by the user (ADR 0084)

        var result = await new RequestExecutor(new HttpClient(handler)).ExecuteAsync(r, null, settings);

        Assert.Null(result.Error);
        Assert.Contains("FILE-CONTENT", handler.Body);
        Assert.StartsWith("multipart/form-data", handler.ContentType);
        File.Delete(path);                          // the stream must be closed after the send
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Executor_reports_a_missing_upload_file_as_an_error_result_without_sending()
    {
        var r = Post(BodyType.FormData);
        r.FormDataFields.Add(new FormField { Key = "f", Value = Path.Combine(dir, "nope.bin"), IsFile = true });
        var handler = new RecordingHandler();
        var settings = new RequestSettings();
        ChosenFiles.Allow(settings, [Path.Combine(dir, "nope.bin")]);   // chosen, then deleted

        var result = await new RequestExecutor(new HttpClient(handler)).ExecuteAsync(r, null, settings);

        Assert.NotNull(result.Error);
        Assert.Contains("nope.bin", result.Error);
        Assert.Null(handler.Body);
    }

    // ---- editor view model ----

    [Fact]
    public void Switching_body_type_announces_the_panel_flags_and_keeps_every_types_content()
    {
        var vm = new RequestEditorViewModel();
        vm.Body = "raw";
        vm.UrlEncodedFields.Add(new KeyValue { Key = "k", Value = "v" });
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.BodyType = BodyType.FormData;

        Assert.True(vm.IsFormDataBody);
        Assert.False(vm.IsRawBody);
        Assert.Contains(nameof(RequestEditorViewModel.IsFormDataBody), raised);
        Assert.Contains(nameof(RequestEditorViewModel.IsRawBody), raised);

        vm.BodyType = BodyType.Raw;
        Assert.Equal("raw", vm.Body);
        Assert.Single(vm.UrlEncodedFields);
    }

    [Fact]
    public void Browse_sets_the_path_and_marks_the_row_as_a_file_and_cancel_changes_nothing()
    {
        var vm = new RequestEditorViewModel();
        var row = new FormField { Key = "avatar", Value = "old" };
        vm.FormDataFields.Add(row);

        vm.AskFilePaths = () => null;
        vm.BrowseFileCommand.Execute(row);
        Assert.Equal(("old", false), (row.Value, row.IsFile));

        vm.AskFilePaths = () => [@"C:\pics\me.png"];
        vm.BrowseFileCommand.Execute(row);
        Assert.Equal((@"C:\pics\me.png", true), (row.Value, row.IsFile));
    }

    [Fact]
    public void Loading_a_request_shows_its_body_type_and_fields()
    {
        var r = Post(BodyType.UrlEncoded);
        r.UrlEncodedFields.Add(new KeyValue { Key = "k", Value = "v" });
        var vm = new RequestEditorViewModel();

        vm.Load(r);

        Assert.Equal(BodyType.UrlEncoded, vm.BodyType);
        Assert.True(vm.IsUrlEncodedBody);
        Assert.Equal("k", vm.UrlEncodedFields.Single().Key);
    }

    // ---- postman ----

    [Fact]
    public void Postman_import_reads_urlencoded_and_formdata_bodies()
    {
        var json = """
        { "info": { "name": "x" }, "item": [
          { "name": "enc", "request": { "method": "POST", "url": "http://a", "body": { "mode": "urlencoded",
              "urlencoded": [ { "key": "a", "value": "1" }, { "key": "b", "value": "2", "disabled": true } ] } } },
          { "name": "form", "request": { "method": "POST", "url": "http://b", "body": { "mode": "formdata",
              "formdata": [ { "key": "t", "value": "text", "type": "text" },
                            { "key": "f", "type": "file", "src": "C:\\files\\a.png" },
                            { "key": "g", "type": "file", "src": [ "C:\\files\\b.png", "C:\\files\\c.png" ], "disabled": true } ] } } }
        ] }
        """;

        var result = PostmanImporter.Import(json);
        var (enc, form) = (result.Collection.Requests[0], result.Collection.Requests[1]);

        Assert.Empty(result.Warnings);
        Assert.Equal(BodyType.UrlEncoded, enc.BodyType);
        Assert.Equal([("a", "1", true), ("b", "2", false)], enc.UrlEncodedFields.Select(f => (f.Key, f.Value, f.Enabled)));
        Assert.Equal(BodyType.FormData, form.BodyType);
        Assert.Equal(
            [("t", "text", false, true), ("f", @"C:\files\a.png", true, true), ("g", @"C:\files\b.png", true, false), ("g", @"C:\files\c.png", true, false)],
            form.FormDataFields.Select(f => (f.Key, f.Value, f.IsFile, f.Enabled)));
    }

    [Fact]
    public void Postman_export_writes_urlencoded_and_formdata_and_round_trips()
    {
        var enc = Post(BodyType.UrlEncoded);
        enc.Name = "enc";
        enc.UrlEncodedFields.Add(new KeyValue { Key = "a", Value = "1" });
        enc.UrlEncodedFields.Add(new KeyValue { Key = "b", Value = "2", Enabled = false });
        var form = Post(BodyType.FormData);
        form.Name = "form";
        form.FormDataFields.Add(new FormField { Key = "t", Value = "text" });
        form.FormDataFields.Add(new FormField { Key = "f", Value = @"C:\files\a.png", IsFile = true });
        var original = new Collection { Name = "c", Requests = { enc, form } };

        var json = PostmanExporter.Export(original);
        using (var doc = System.Text.Json.JsonDocument.Parse(json))
        {
            var items = doc.RootElement.GetProperty("item");
            var body0 = items[0].GetProperty("request").GetProperty("body");
            Assert.Equal("urlencoded", body0.GetProperty("mode").GetString());
            Assert.True(body0.GetProperty("urlencoded")[1].GetProperty("disabled").GetBoolean());
            var file = items[1].GetProperty("request").GetProperty("body").GetProperty("formdata")[1];
            Assert.Equal("file", file.GetProperty("type").GetString());
            Assert.Equal(@"C:\files\a.png", file.GetProperty("src").GetString());
            Assert.False(file.TryGetProperty("value", out _));
        }

        var back = PostmanImporter.Import(json);
        Assert.Empty(back.Warnings);
        Assert.Equal(BodyType.UrlEncoded, back.Collection.Requests[0].BodyType);
        Assert.Equal([false, true], back.Collection.Requests[1].FormDataFields.Select(f => f.IsFile));
        Assert.Equal(@"C:\files\a.png", back.Collection.Requests[1].FormDataFields[1].Value);
    }

    [Fact]
    public void Postman_export_omits_a_structured_body_with_no_fields()
    {
        var r = Post(BodyType.FormData);
        r.Name = "empty";

        using var doc = System.Text.Json.JsonDocument.Parse(PostmanExporter.Export(new Collection { Name = "c", Requests = { r } }));

        Assert.False(doc.RootElement.GetProperty("item")[0].GetProperty("request").TryGetProperty("body", out _));
    }

    [Fact]
    public void Postman_unknown_body_modes_are_reported_as_skipped()
    {
        var json = """{ "info": { "name": "x" }, "item": [ { "name": "g", "request": { "method": "POST", "url": "http://a", "body": { "mode": "mystery" } } } ] }""";

        var result = PostmanImporter.Import(json);

        Assert.Contains(result.Warnings, w => w.Contains("unsupported body mode"));
    }

    [Fact]
    public void Postman_binary_file_import_and_export_round_trip()
    {
        var json = """{ "info": { "name": "x" }, "item": [ { "name": "bin", "request": { "method": "PUT", "url": "http://a/upload", "body": { "mode": "file", "file": { "src": "/tmp/archive.bin" } } } } ] }""";

        var imported = PostmanImporter.Import(json);
        Assert.Empty(imported.Warnings);
        var req = imported.Collection.Requests.Single();
        Assert.Equal(BodyType.Binary, req.BodyType);
        Assert.Equal("/tmp/archive.bin", req.BinaryFilePath);

        using var doc = System.Text.Json.JsonDocument.Parse(PostmanExporter.Export(imported.Collection));
        var body = doc.RootElement.GetProperty("item")[0].GetProperty("request").GetProperty("body");
        Assert.Equal("file", body.GetProperty("mode").GetString());
        Assert.Equal("/tmp/archive.bin", body.GetProperty("file").GetProperty("src").GetString());
    }

    [Fact]
    public async Task Binary_body_sends_raw_bytes_with_mime_type_and_no_multipart_wrapping()
    {
        byte[] payload = [0x00, 0xFF, 0x42, 0x13, 0x89];
        var binPath = Path.Combine(dir, "payload.bin");
        File.WriteAllBytes(binPath, payload);

        var r = Post(BodyType.Binary);
        r.Method = "PUT";
        r.BinaryFilePath = binPath;

        using var msg = RequestBuilder.Build(r, null);
        Assert.NotNull(msg.Content);
        Assert.IsNotType<MultipartContent>(msg.Content);
        Assert.IsNotType<MultipartFormDataContent>(msg.Content);
        Assert.Equal("application/octet-stream", msg.Content!.Headers.ContentType?.MediaType);
        var sent = await msg.Content.ReadAsByteArrayAsync();
        Assert.Equal(payload, sent);

        var pngPath = Path.Combine(dir, "icon.png");
        File.WriteAllBytes(pngPath, payload);
        r.BinaryFilePath = pngPath;
        using var pngMsg = RequestBuilder.Build(r, null);
        Assert.Equal("image/png", pngMsg.Content!.Headers.ContentType?.MediaType);
    }

    [Fact]
    public void Binary_body_honours_explicit_content_type_header()
    {
        var binPath = Path.Combine(dir, "data.bin");
        File.WriteAllBytes(binPath, [1, 2, 3]);

        var r = Post(BodyType.Binary);
        r.BinaryFilePath = binPath;
        r.Headers.Add(new KeyValue { Key = "Content-Type", Value = "application/vnd.custom+bin", Enabled = true });

        using var msg = RequestBuilder.Build(r, null);
        Assert.Equal("application/vnd.custom+bin", msg.Content!.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Binary_body_resolves_variables_and_handles_empty_or_missing_file()
    {
        var binPath = Path.Combine(dir, "var.bin");
        File.WriteAllBytes(binPath, [9, 8, 7]);
        var env = new EnvironmentSet { Vars = { new() { Key = "dir", Value = dir } } };

        var r = Post(BodyType.Binary);
        using (var emptyMsg = RequestBuilder.Build(r, env))
            Assert.Null(emptyMsg.Content);

        r.BinaryFilePath = "{{dir}}/var.bin";
        using (var varMsg = RequestBuilder.Build(r, env))
            Assert.Equal([9, 8, 7], await varMsg.Content!.ReadAsByteArrayAsync());

        r.BinaryFilePath = Path.Combine(dir, "does-not-exist.bin");
        Assert.Throws<FileNotFoundException>(() => RequestBuilder.Build(r, null));
    }

    [Fact]
    public void Binary_file_path_is_null_when_empty_so_non_binary_requests_hash_identically()
    {
        var a = Post(BodyType.Raw);
        var b = Post(BodyType.Raw);
        b.Id = a.Id;
        b.BinaryFilePath = "";

        Assert.Null(b.BinaryFilePath);
        Assert.Equal(a.ContentHash(), b.ContentHash());
    }

    [Fact]
    public async Task Editor_binary_body_updates_has_body_mime_type_and_browse_clear_commands()
    {
        var vm = new RequestEditorViewModel { AskBinaryFilePathAsync = () => Task.FromResult<string?>(@"C:\uploads\clip.png") };
        vm.BodyType = BodyType.Binary;

        Assert.True(vm.IsBinaryBody);
        Assert.False(vm.HasBody);
        Assert.Equal("application/octet-stream", vm.BinaryFileMimeType);

        await vm.BrowseBinaryFileCommand.ExecuteAsync(null);
        Assert.Equal(@"C:\uploads\clip.png", vm.BinaryFilePath);
        Assert.Equal("image/png", vm.BinaryFileMimeType);
        Assert.True(vm.HasBody);

        vm.ClearBinaryFileCommand.Execute(null);
        Assert.Equal("", vm.BinaryFilePath);
        Assert.False(vm.HasBody);
    }

    [Fact]
    public void CodeGenerator_emits_binary_file_upload_without_opening_file()
    {
        var r = Post(BodyType.Binary);
        r.Method = "PUT";
        r.BinaryFilePath = "/nonexistent/path/video.bin";

        var curl = CodeGenerator.Generate("cURL", r, null);
        Assert.Contains("--data-binary '@/nonexistent/path/video.bin'", curl);
        Assert.Contains("Content-Type: application/octet-stream", curl);

        var ps = CodeGenerator.Generate("PowerShell", r, null);
        Assert.Contains("-InFile '/nonexistent/path/video.bin'", ps);

        var cs = CodeGenerator.Generate("C# HttpClient", r, null);
        Assert.Contains("new StreamContent(File.OpenRead(\"/nonexistent/path/video.bin\"))", cs);

        var js = CodeGenerator.Generate("JavaScript fetch", r, null);
        Assert.Contains("fs.readFileSync(\"/nonexistent/path/video.bin\")", js);
    }

    [Fact]
    public void CurlImporter_upload_file_sets_binary_body_type_and_path()
    {
        var r = CurlImporter.Parse("curl -T /tmp/payload.bin https://x.test/upload")!;

        Assert.Equal("PUT", r.Method);
        Assert.Equal(BodyType.Binary, r.BodyType);
        Assert.Equal("/tmp/payload.bin", r.BinaryFilePath);
    }

    [Fact]
    public void Postman_graphql_import_and_export_round_trip()
    {
        var json = """{ "info": { "name": "x" }, "item": [ { "name": "g", "request": { "method": "POST", "url": "http://a", "body": { "mode": "graphql", "graphql": { "query": "{ user { id } }", "variables": "{\"id\":1}" } } } } ] }""";

        var imported = PostmanImporter.Import(json);
        Assert.Empty(imported.Warnings);
        var req = imported.Collection.Requests.Single();
        Assert.Equal(BodyType.GraphQL, req.BodyType);
        Assert.Equal("{ user { id } }", req.GraphQLQuery);
        Assert.Equal("{\"id\":1}", req.GraphQLVariables);

        using var doc = System.Text.Json.JsonDocument.Parse(PostmanExporter.Export(imported.Collection));
        var body = doc.RootElement.GetProperty("item")[0].GetProperty("request").GetProperty("body");
        Assert.Equal("graphql", body.GetProperty("mode").GetString());
        Assert.Equal("{ user { id } }", body.GetProperty("graphql").GetProperty("query").GetString());
        Assert.Equal("{\"id\":1}", body.GetProperty("graphql").GetProperty("variables").GetString());
    }
}

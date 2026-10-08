using System.Text.Json;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class RawLanguageAndMultiFileTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("ghostman-raw").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    static RequestDef Raw(string body, RawLanguage language = RawLanguage.Auto) =>
        new() { Method = "POST", Url = "http://x.test/u", Body = body, RawLanguage = language };

    static string ContentType(RequestDef r)
    {
        using var msg = RequestBuilder.Build(r, null);
        return msg.Content!.Headers.ContentType!.MediaType!;
    }

    // ---- raw language ----

    [Theory]
    [InlineData(RawLanguage.Text, "{\"a\":1}", "text/plain")]       // explicit wins over what the body looks like
    [InlineData(RawLanguage.Json, "plain words", "application/json")]
    [InlineData(RawLanguage.Xml, "<a/>", "application/xml")]
    [InlineData(RawLanguage.Html, "<p>x</p>", "text/html")]
    [InlineData(RawLanguage.JavaScript, "let a;", "application/javascript")]
    [InlineData(RawLanguage.Auto, "  [1,2]", "application/json")]    // old behaviour for data saved before the picker
    [InlineData(RawLanguage.Auto, "hello", "text/plain")]
    public void Raw_language_sets_the_content_type(RawLanguage language, string body, string expected) =>
        Assert.Equal(expected, ContentType(Raw(body, language)));

    [Fact]
    public void An_explicit_Content_Type_header_still_wins()
    {
        var r = Raw("<a/>", RawLanguage.Xml);
        r.Headers.Add(new KeyValue { Key = "content-type", Value = "application/vnd.api+json" });

        Assert.Equal("application/vnd.api+json", ContentType(r));
    }

    [Fact]
    public void Old_data_without_a_language_loads_as_Auto_and_the_language_survives_clone_and_save()
    {
        Assert.Equal(RawLanguage.Auto, JsonSerializer.Deserialize<RequestDef>("""{ "Body": "x" }""")!.RawLanguage);

        var json = JsonSerializer.Serialize(Raw("<a/>", RawLanguage.Xml));

        Assert.Contains("\"Xml\"", json);
        Assert.Equal(RawLanguage.Xml, JsonSerializer.Deserialize<RequestDef>(json)!.RawLanguage);
        Assert.Equal(RawLanguage.Xml, Raw("<a/>", RawLanguage.Xml).Clone().RawLanguage);
    }

    [Fact]
    public void Editor_exposes_the_language_and_the_picker_lists_every_value()
    {
        var vm = new RequestEditorViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.RawLanguage = RawLanguage.Html;

        Assert.Equal(RawLanguage.Html, vm.Request.RawLanguage);
        Assert.Contains(nameof(RequestEditorViewModel.RawLanguage), raised);
        Assert.Equal(Enum.GetValues<RawLanguage>(), RequestEditorViewModel.RawLanguages);
    }

    [Theory]
    [InlineData("json", RawLanguage.Json)]
    [InlineData("XML", RawLanguage.Xml)]
    [InlineData("javascript", RawLanguage.JavaScript)]
    [InlineData("text", RawLanguage.Text)]
    [InlineData("graphql", RawLanguage.Auto)]
    [InlineData("", RawLanguage.Auto)]
    public void Postman_language_names_are_read_leniently(string name, RawLanguage expected) =>
        Assert.Equal(expected, RawLanguages.FromPostman(name));

    [Fact]
    public void Postman_round_trip_keeps_the_language_and_Auto_exports_the_guess()
    {
        var collection = new Collection { Name = "c", Requests = { Raw("<a/>", RawLanguage.Xml), Raw("{\"a\":1}"), Raw("hello") } };

        var back = PostmanImporter.Import(PostmanExporter.Export(collection)).Collection.Requests;

        Assert.Equal([RawLanguage.Xml, RawLanguage.Json, RawLanguage.Text], back.Select(r => r.RawLanguage));
    }

    // ---- several files in one form-data field ----

    [Fact]
    public void Browse_with_several_files_fills_the_row_and_adds_one_row_per_extra_file_below_it_with_the_same_key()
    {
        var vm = new RequestEditorViewModel();
        var first = new FormField { Key = "files", Enabled = false };
        var other = new FormField { Key = "note", Value = "keep" };
        vm.FormDataFields.Add(first);
        vm.FormDataFields.Add(other);
        vm.AskFilePaths = () => [@"C:\a.png", @"C:\b.png", @"C:\c.png"];

        vm.BrowseFileCommand.Execute(first);

        Assert.Equal([@"C:\a.png", @"C:\b.png", @"C:\c.png", "keep"], vm.FormDataFields.Select(f => f.Value));
        Assert.Equal(["files", "files", "files", "note"], vm.FormDataFields.Select(f => f.Key));
        Assert.All(vm.FormDataFields.Take(3), f => Assert.True(f.IsFile && !f.Enabled));   // inherits the row's on/off state
    }

    [Fact]
    public void Browse_with_an_empty_answer_changes_nothing()
    {
        var vm = new RequestEditorViewModel();
        var row = new FormField { Key = "f", Value = "old" };
        vm.FormDataFields.Add(row);
        vm.AskFilePaths = () => [];

        vm.BrowseFileCommand.Execute(row);

        Assert.Equal(("old", false, 1), (row.Value, row.IsFile, vm.FormDataFields.Count));
    }

    [Fact]
    public void Rows_with_the_same_key_are_sent_as_separate_parts_of_that_field()
    {
        var a = Path.Combine(dir, "a.txt"); File.WriteAllText(a, "AAA");
        var b = Path.Combine(dir, "b.txt"); File.WriteAllText(b, "BBB");
        var r = new RequestDef { Method = "POST", Url = "http://x.test/u", BodyType = BodyType.FormData };
        r.FormDataFields.Add(new FormField { Key = "docs", Value = a, IsFile = true });
        r.FormDataFields.Add(new FormField { Key = "docs", Value = b, IsFile = true });

        using var msg = RequestBuilder.Build(r, null);
        var body = msg.Content!.ReadAsStringAsync().GetAwaiter().GetResult();

        Assert.Equal(2, body.Split("name=docs").Length - 1);
        Assert.Contains("filename=a.txt", body);
        Assert.Contains("filename=b.txt", body);
    }

    [Fact]
    public void Postman_import_turns_a_list_of_files_into_one_row_per_file()
    {
        var json = """
        { "info": { "name": "c" }, "item": [ { "name": "up", "request": { "method": "POST", "url": "http://x.test",
            "body": { "mode": "formdata", "formdata": [
                { "key": "docs", "type": "file", "src": [ "/a.png", "/b.png" ] },
                { "key": "one", "type": "file", "src": "/c.png" },
                { "key": "none", "type": "file" },
                { "key": "t", "type": "text", "value": "v", "disabled": true } ] } } } ] }
        """;

        var fields = PostmanImporter.Import(json).Collection.Requests[0].FormDataFields;

        Assert.Equal([("docs", "/a.png", true, true), ("docs", "/b.png", true, true), ("one", "/c.png", true, true), ("none", "", true, true), ("t", "v", false, false)],
            fields.Select(f => (f.Key, f.Value, f.IsFile, f.Enabled)));
    }

    [Fact]
    public void The_language_picker_is_in_the_window_bound_to_the_editor_and_only_shown_for_raw_bodies() => UiHarness.InWindow((window, vm) =>
    {
        var picker = (System.Windows.Controls.ComboBox)window.FindName("RawLanguagePicker");
        Assert.Equal(RawLanguage.Auto, picker.SelectedItem);
        Assert.Equal(System.Windows.Visibility.Visible, picker.Visibility);

        picker.SelectedItem = RawLanguage.Xml;
        Assert.Equal(RawLanguage.Xml, vm.Editor.RawLanguage);

        vm.Editor.BodyType = BodyType.FormData;
        Assert.Equal(System.Windows.Visibility.Collapsed, picker.Visibility);
    });
}

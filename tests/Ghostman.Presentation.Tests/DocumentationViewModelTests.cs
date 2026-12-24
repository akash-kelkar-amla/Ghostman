using System.Collections.ObjectModel;
using System.Net;
using System.Text;
using System.Text.Json;
using Ghostman.Core.Ai;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Presentation.Tests;

public class DocumentationViewModelTests
{
    sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
            return respond(request, body);
        }
    }

    static string InteractionJson(string text) => JsonSerializer.Serialize(new
    {
        id = "v1_doc",
        status = "completed",
        steps = new[]
        {
            new
            {
                type = "model_output",
                content = new[] { new { type = "text", text } },
            },
        },
    });

    [Fact]
    public async Task RequestEditorViewModel_tracks_documentation_and_generates_via_delegate()
    {
        var editor = new RequestEditorViewModel();
        editor.Load(new RequestDef { Name = "Get User", Method = "GET", Url = "https://api.example.com/users/1" });

        Assert.False(editor.HasDocumentation);
        Assert.Equal("", editor.Documentation);

        editor.GenerateDocumentationAsync = (_, _) => Task.FromResult("Fetches a user by ID.");
        await editor.GenerateDocumentationCommand.ExecuteAsync(null);

        Assert.True(editor.HasDocumentation);
        Assert.Equal("Fetches a user by ID.", editor.Documentation);
        Assert.Contains("Fetches a user by ID.", editor.ComposedDocumentation);
    }

    [Fact]
    public async Task DocumentationViewModel_composes_and_generates_for_folder_and_collection()
    {
        var count = 0;
        var handler = new StubHandler((_, _) =>
        {
            count++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(InteractionJson($"AI Doc #{count}"), Encoding.UTF8, "application/json"),
            };
        });
        var client = new AiClient(new AiProviderFactory(new HttpClient(handler)));
        var settings = new RequestSettings { GeminiApiKey = "test-key" };

        var col = new Collection { Name = "Shop" };
        var folder = new Folder { Id = "f1", Name = "Products" };
        var req = new RequestDef { Name = "List Products", FolderId = "f1", Method = "GET", Url = "/products" };
        col.Folders.Add(folder);
        col.Requests.Add(req);

        var changed = false;
        var vm = new DocumentationViewModel(col, folder, settings, client, () => changed = true);
        Assert.True(vm.IsFolder);
        Assert.Contains("# Products", vm.ComposedMarkdown);

        await vm.GenerateCommand.ExecuteAsync(null);

        Assert.True(changed);
        Assert.Equal("AI Doc #1", req.Documentation);
        Assert.Equal("AI Doc #2", folder.Documentation);
        Assert.Contains("AI Doc #1", vm.ComposedMarkdown);
        Assert.Contains("AI Doc #2", vm.ComposedMarkdown);
        Assert.False(vm.HasError);

        string? copied = null;
        vm.CopyToClipboard = s => copied = s;
        vm.CopyMarkdownCommand.Execute(null);
        Assert.Equal(vm.ComposedMarkdown, copied);
    }

    [Fact]
    public void CollectionsViewModel_raises_DocumentationRequested_for_collection_folder_and_request()
    {
        var col = new Collection { Name = "Users" };
        var folder = new Folder { Id = "f1", Name = "Admin" };
        var req = new RequestDef { Name = "Ban User", FolderId = "f1", Method = "POST", Url = "/ban" };
        col.Folders.Add(folder);
        col.Requests.Add(req);

        var vm = new CollectionsViewModel(new ObservableCollection<Collection>([col]));
        var events = new List<(Collection Owner, object Target, bool Auto)>();
        vm.DocumentationRequested += (owner, target, auto) => events.Add((owner, target, auto));

        vm.Selected = col;
        vm.ViewDocumentationCommand.Execute(null);
        vm.Selected = folder;
        vm.GenerateDocumentationCommand.Execute(null);
        vm.Selected = req;
        vm.GenerateDocumentationCommand.Execute(null);

        Assert.Equal(3, events.Count);
        Assert.Equal((col, (object)col, false), events[0]);
        Assert.Equal((col, (object)folder, true), events[1]);
        Assert.Equal((col, (object)req, true), events[2]);
    }

    [Fact]
    public async Task Generate_asks_for_the_selected_providers_key_even_when_a_gemini_key_is_saved()
    {
        var previous = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
        try
        {
            var settings = new RequestSettings { GeminiApiKey = "test-key" };
            settings.Ai.ActiveProvider = AiProviderKind.Anthropic;
            var sent = false;
            var handler = new StubHandler((_, _) => { sent = true; return new HttpResponseMessage(HttpStatusCode.OK); });
            var vm = new DocumentationViewModel(new Collection { Name = "Shop" }, null, settings, new AiClient(new AiProviderFactory(new HttpClient(handler))));

            await vm.GenerateCommand.ExecuteAsync(null);

            Assert.Contains("Anthropic Claude API key", vm.ErrorMessage);
            Assert.False(sent);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", previous);
        }
    }
}

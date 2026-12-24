using System.Net;
using System.Text;
using System.Text.Json;
using Ghostman.Core.Ai;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;

namespace Ghostman.Core.Tests;

public class DocumentationTests
{
    sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
            Bodies.Add(body);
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
    public void RequestDef_documentation_preserves_hash_when_null_and_copies_on_clone()
    {
        var r1 = new RequestDef { Id = "r1", Name = "Get Users", Method = "GET", Url = "https://api.example.com/users" };
        var hashWithoutDoc = r1.ContentHash();

        r1.Documentation = "";
        Assert.Null(r1.Documentation);
        Assert.Equal(hashWithoutDoc, r1.ContentHash());

        r1.Documentation = "## Get Users\nReturns all users.";
        Assert.NotEqual(hashWithoutDoc, r1.ContentHash());

        var cloned = r1.Clone();
        Assert.Equal(r1.Documentation, cloned.Documentation);

        var target = new RequestDef();
        target.CopyFrom(r1);
        Assert.Equal(r1.Documentation, target.Documentation);
    }

    [Fact]
    public void Folder_and_collection_documentation_preserve_hash_when_null_and_copy_on_snapshot()
    {
        var folder = new Folder { Id = "f1", Name = "Users" };
        var folderHashWithoutDoc = folder.ContentHash();
        folder.Documentation = "";
        Assert.Null(folder.Documentation);
        Assert.Equal(folderHashWithoutDoc, folder.ContentHash());

        folder.Documentation = "User endpoints overview.";
        Assert.NotEqual(folderHashWithoutDoc, folder.ContentHash());
        var folderSnap = folder.Snapshot();
        Assert.Equal(folder.Documentation, folderSnap.Documentation);

        var col = new Collection { Id = "c1", Name = "Shop API" };
        var colHashWithoutDoc = col.ContentHash();
        col.Documentation = "";
        Assert.Null(col.Documentation);
        Assert.Equal(colHashWithoutDoc, col.ContentHash());

        col.Documentation = "Main Shop API overview.";
        Assert.NotEqual(colHashWithoutDoc, col.ContentHash());
        var colSnap = col.Snapshot();
        Assert.Equal(col.Documentation, colSnap.Documentation);
        Assert.Equal(col.ContentHash(), colSnap.ContentHash());
    }

    [Fact]
    public async Task GenerateRequestDocumentationAsync_redacts_sensitive_headers_and_tokens()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(InteractionJson("```markdown\n### Login\nAuthenticates a user.\n```"), Encoding.UTF8, "application/json"),
        });
        var client = new AiClient(new AiProviderFactory(new HttpClient(handler)));
        var req = new RequestDef
        {
            Name = "Login",
            Method = "POST",
            Url = "https://api.example.com/login?api_key=secret-query-key",
            Headers = [new KeyValue { Key = "Authorization", Value = "Bearer super-secret-jwt", Enabled = true }],
            Body = "{\"password\":\"hunter2\"}",
            RawLanguage = RawLanguage.Json,
        };

        var doc = await client.GenerateRequestDocumentationAsync(req, null, "Keep it brief", new RequestSettings { GeminiApiKey = "test-key" });

        Assert.Equal("### Login\nAuthenticates a user.", doc);
        var sent = Assert.Single(handler.Bodies);
        Assert.DoesNotContain("super-secret-jwt", sent);
        Assert.DoesNotContain("secret-query-key", sent);
        Assert.DoesNotContain("hunter2", sent);
        Assert.Contains("[redacted]", sent);
        Assert.Contains("Keep it brief", sent);
    }

    [Fact]
    public void DocumentationComposer_composes_collection_folders_and_requests_recursively()
    {
        var col = new Collection { Name = "Billing API", Documentation = "Billing service endpoints." };
        var rootReq = new RequestDef { Name = "Health", Method = "GET", Url = "https://api.example.com/health", Documentation = "Checks service health." };
        var parentFolder = new Folder { Id = "f1", Name = "Invoices", Documentation = "Manage invoices." };
        var childFolder = new Folder { Id = "f2", Name = "Items", ParentId = "f1", Documentation = "Invoice line items." };
        var r1 = new RequestDef { Name = "List Invoices", FolderId = "f1", Method = "GET", Url = "/invoices", Documentation = "Lists invoices." };
        var r2 = new RequestDef { Name = "Add Item", FolderId = "f2", Method = "POST", Url = "/invoices/:id/items" };

        col.Folders.Add(parentFolder);
        col.Folders.Add(childFolder);
        col.Requests.Add(rootReq);
        col.Requests.Add(r1);
        col.Requests.Add(r2);

        var folderMd = DocumentationComposer.ComposeFolder(col, parentFolder);
        Assert.Contains("# Invoices", folderMd);
        Assert.Contains("Manage invoices.", folderMd);
        Assert.Contains("## List Invoices", folderMd);
        Assert.Contains("Lists invoices.", folderMd);
        Assert.Contains("## Items", folderMd);
        Assert.Contains("### Add Item", folderMd);
        Assert.Contains("*No documentation yet.*", folderMd);

        var colMd = DocumentationComposer.ComposeCollection(col);
        Assert.Contains("# Billing API", colMd);
        Assert.Contains("Billing service endpoints.", colMd);
        Assert.Contains("## Health", colMd);
        Assert.Contains("## Invoices", colMd);
        Assert.Contains("### Items", colMd);
    }

    [Fact]
    public async Task DocumentationGenerator_folder_recursive_respects_mode_and_bottom_up_order()
    {
        var prompts = new List<string>();
        var handler = new StubHandler((_, body) =>
        {
            prompts.Add(body);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(InteractionJson($"Generated #{prompts.Count}"), Encoding.UTF8, "application/json"),
            };
        });
        var client = new AiClient(new AiProviderFactory(new HttpClient(handler)));
        var generator = new DocumentationGenerator(client);

        var col = new Collection { Name = "API" };
        var parent = new Folder { Id = "f1", Name = "Auth" };
        var child = new Folder { Id = "f2", Name = "Tokens", ParentId = "f1" };
        var existingReq = new RequestDef { Name = "Login", FolderId = "f1", Method = "POST", Url = "/login", Documentation = "Existing login doc." };
        var missingReq = new RequestDef { Name = "Refresh", FolderId = "f2", Method = "POST", Url = "/refresh" };
        col.Folders.Add(parent);
        col.Folders.Add(child);
        col.Requests.Add(existingReq);
        col.Requests.Add(missingReq);

        var progressReports = new List<DocumentationProgress>();
        var result = await generator.GenerateForFolderAsync(
            col,
            parent,
            DocumentationGenerationMode.MissingOnly,
            instructions: null,
            settings: new RequestSettings { GeminiApiKey = "test-key" },
            progress: new Progress<DocumentationProgress>(p => progressReports.Add(p)));

        Assert.Equal(3, result.GeneratedCount); // missingReq + child + parent
        Assert.Equal(1, result.SkippedCount);   // existingReq
        Assert.Empty(result.Errors);
        Assert.Equal("Existing login doc.", existingReq.Documentation);
        Assert.Equal("Generated #1", missingReq.Documentation);
        Assert.Equal("Generated #2", child.Documentation);
        Assert.Equal("Generated #3", parent.Documentation);
        // Parent prompt should see child's generated overview
        Assert.Contains("Generated #2", prompts[2]);
    }

    [Fact]
    public async Task DocumentationGenerator_collection_handles_partial_errors_and_keeps_progress()
    {
        var call = 0;
        var handler = new StubHandler((_, _) =>
        {
            call++;
            if (call == 1)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{\"error\":{\"message\":\"boom\"}}", Encoding.UTF8, "application/json") };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(InteractionJson($"Doc #{call}"), Encoding.UTF8, "application/json"),
            };
        });
        var client = new AiClient(new AiProviderFactory(new HttpClient(handler)));
        var generator = new DocumentationGenerator(client);

        var col = new Collection { Name = "Orders" };
        var r1 = new RequestDef { Name = "FailReq", Method = "GET", Url = "/fail" };
        var r2 = new RequestDef { Name = "OkReq", Method = "GET", Url = "/ok" };
        col.Requests.Add(r1);
        col.Requests.Add(r2);

        var result = await generator.GenerateForCollectionAsync(col, DocumentationGenerationMode.RegenerateAll, null, new RequestSettings { GeminiApiKey = "test-key" });

        Assert.Equal(2, result.GeneratedCount); // OkReq + Collection overview
        Assert.Single(result.Errors);
        Assert.Null(r1.Documentation);
        Assert.Equal("Doc #2", r2.Documentation);
        Assert.Equal("Doc #3", col.Documentation);
    }

    [Fact]
    public async Task GeminiProvider_retries_transient_503_and_falls_back_to_next_model()
    {
        var requestedModels = new List<string>();
        var handler = new StubHandler((_, body) =>
        {
            using var doc = JsonDocument.Parse(body);
            var model = doc.RootElement.GetProperty("model").GetString() ?? "";
            requestedModels.Add(model);
            if (model == GeminiProvider.DefaultModel)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{\"error\":{\"message\":\"high demand\"}}", Encoding.UTF8, "application/json") };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(InteractionJson("Fallback doc"), Encoding.UTF8, "application/json"),
            };
        });
        var client = new GeminiProvider(new HttpClient(handler), "test-key", delayAsync: (_, _) => Task.CompletedTask);
        var req = new RequestDef { Name = "Ping", Method = "GET", Url = "https://api.example.com/ping" };

        var doc = await client.CompleteAsync(AiPrompts.BuildRequestDocumentation(req, null, null));

        Assert.Equal("Fallback doc", doc);
        Assert.Equal([GeminiProvider.DefaultModel, GeminiProvider.DefaultModel, "gemini-4-argon"], requestedModels);
    }
}

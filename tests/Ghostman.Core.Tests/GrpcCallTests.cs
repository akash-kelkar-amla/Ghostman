using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Ghostman.Core.Grpc;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;

namespace Ghostman.Core.Tests;

/// <summary>gRPC schema loading and calls against an in-process server (ADR 0080).</summary>
public class GrpcCallTests(EchoGrpcServer server) : IClassFixture<EchoGrpcServer>
{
    static readonly RequestSettings Settings = new();
    static readonly GrpcSchema Schema = DynamicProtoCodecTests.Schema();

    static MethodDescriptor Method(string name) => Schema.FindMethod($"ghostman.test.Echo/{name}")!;

    static int Index(string json) => JsonNode.Parse(json)!["index"]?.GetValue<int>() ?? 0;
    static string? Text(string json) => JsonNode.Parse(json)!["text"]?.GetValue<string>();

    sealed record Reply(StatusCode Status, string Detail, IReadOnlyList<KeyValuePair<string, string>> Headers, IReadOnlyList<KeyValuePair<string, string>> Trailers, List<string> Messages);

    // Sends every message, completes and collects the responses, as the gRPC tab does.
    static async Task<Reply> InvokeAsync(string url, MethodDescriptor method, string[] messages, KeyValue[] metadata, RequestSettings settings, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        GrpcCall call;
        try { call = GrpcCaller.Start(url, method, metadata, settings, timeout, ct); }
        catch (Exception e) when (GrpcCaller.IsSetupError(e)) { return new(StatusCode.InvalidArgument, e.Message, [], [], []); }

        await using (call)
        {
            var received = new List<string>();
            var reading = Task.Run(async () => { await foreach (var m in call.ReadAllAsync()) received.Add(m); }, CancellationToken.None);
            foreach (var json in messages)
                if (await call.SendAsync(json) != null) break;
            await call.CompleteAsync();
            await reading;
            var result = await call.FinishAsync();
            return new(result.Status, result.Detail, result.Headers, result.Trailers, received);
        }
    }

    [Fact]
    public async Task Reflection_lists_the_servers_services_and_their_methods()
    {
        var schema = await GrpcSchema.FromReflectionAsync(server.Url, [], Settings);

        var echo = Assert.Single(schema.Services);
        Assert.Equal("ghostman.test.Echo", echo.FullName);
        var bidi = schema.FindMethod("ghostman.test.Echo/Bidi")!;
        Assert.True(bidi.IsClientStreaming && bidi.IsServerStreaming);
        Assert.Equal("ghostman.test.Echo/Bidi", GrpcSchema.NameOf(bidi));
    }

    [Fact]
    public async Task Unary_call_returns_the_message_headers_trailers_and_OK()
    {
        var result = await InvokeAsync(server.Url, Method("Unary"), ["""{ "text": "hi", "count": 4 }"""],
            [new KeyValue { Key = "X-Echo", Value = "back" }, new KeyValue { Key = "x-off", Value = "no", Enabled = false }], Settings);

        Assert.True(result.Status == StatusCode.OK, $"{result.Status}: {result.Detail}");
        var message = Assert.Single(result.Messages);
        Assert.Equal("hi", Text(message));
        Assert.Equal(4, Index(message));
        Assert.Contains(KeyValuePair.Create("x-echo", "back"), result.Headers);
        Assert.Contains(KeyValuePair.Create("x-trailer", "done"), result.Trailers);
    }

    [Fact]
    public async Task Server_streaming_collects_every_message()
    {
        var result = await InvokeAsync(server.Url, Method("ServerStream"), ["""{ "text": "s", "count": 3 }"""], [], Settings);

        Assert.Equal(StatusCode.OK, result.Status);
        Assert.Equal([0, 1, 2], result.Messages.Select(Index));
    }

    [Fact]
    public async Task Client_streaming_sends_every_message_then_completes()
    {
        var result = await InvokeAsync(server.Url, Method("ClientStream"),
            ["""{ "text": "a" }""", """{ "text": "b" }""", """{ "text": "c" }"""], [], Settings);

        var message = Assert.Single(result.Messages);
        Assert.Equal("a,b,c", Text(message));
        Assert.Equal(3, Index(message));
    }

    [Fact]
    public async Task Bidirectional_call_answers_each_message_as_it_is_sent()
    {
        await using var call = GrpcCaller.Start(server.Url, Method("Bidi"), [], Settings);
        var reader = call.ReadAllAsync().GetAsyncEnumerator();

        Assert.Null(await call.SendAsync("""{ "text": "one" }"""));
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal("ONE", Text(reader.Current));
        Assert.Null(await call.SendAsync("""{ "text": "two" }"""));
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal("TWO", Text(reader.Current));
        Assert.NotNull(await call.SendAsync("""{ "wrong": 1 }"""));
        await call.CompleteAsync();
        Assert.False(await reader.MoveNextAsync());

        Assert.Equal(StatusCode.OK, (await call.FinishAsync()).Status);
    }

    [Fact]
    public async Task A_server_error_is_a_status_with_its_detail_and_trailers_not_an_exception()
    {
        var result = await InvokeAsync(server.Url, Method("Fail"), ["{}"], [], Settings);

        Assert.Equal(StatusCode.NotFound, result.Status);
        Assert.Equal("no such thing", result.Detail);
        Assert.Contains(KeyValuePair.Create("x-why", "because"), result.Trailers);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public async Task The_timeout_is_the_calls_deadline()
    {
        var result = await InvokeAsync(server.Url, Method("Slow"), ["{}"], [], Settings, TimeSpan.FromMilliseconds(200));

        Assert.Equal(StatusCode.DeadlineExceeded, result.Status);
    }

    [Fact]
    public async Task Cancelling_ends_the_call_as_Cancelled()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var result = await InvokeAsync(server.Url, Method("Slow"), ["{}"], [], Settings, ct: cts.Token);

        Assert.Equal(StatusCode.Cancelled, result.Status);
    }

    [Fact]
    public async Task A_bad_message_fails_before_anything_is_sent()
    {
        await using var call = GrpcCaller.Start("http://127.0.0.1:1", Method("Unary"), [], Settings);

        Assert.Contains("count", await call.SendAsync("""{ "count": "many" }"""));
    }

    [Theory]
    [InlineData("not a url at all")]
    [InlineData("ftp://host")]
    public async Task An_unusable_address_is_a_status_not_an_exception(string url)
    {
        var result = await InvokeAsync(url, Method("Unary"), ["{}"], [], Settings);

        Assert.Equal(StatusCode.InvalidArgument, result.Status);
    }

    [Fact]
    public async Task Binary_metadata_must_be_base64()
    {
        var result = await InvokeAsync(server.Url, Method("Unary"), ["{}"], [new KeyValue { Key = "trace-bin", Value = "%%" }], Settings);

        Assert.Equal(StatusCode.InvalidArgument, result.Status);
        Assert.Contains("base64", result.Detail);
    }

    [Fact]
    public async Task A_server_that_is_not_there_is_Unavailable()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();   // a port that was just free

        var result = await InvokeAsync($"http://127.0.0.1:{port}", Method("Unary"), ["{}"], [], Settings);

        Assert.Equal(StatusCode.Unavailable, result.Status);
    }

    [Theory]
    [InlineData("localhost:5001", "https://localhost:5001/")]
    [InlineData("grpcs://api.example.com", "https://api.example.com/")]
    [InlineData("grpc://127.0.0.1:50051", "http://127.0.0.1:50051/")]
    [InlineData(" http://h:1 ", "http://h:1/")]
    public void The_address_defaults_to_TLS_and_maps_grpc_schemes(string url, string expected)
    {
        Assert.Equal(expected, GrpcCaller.Address(url).ToString());
    }

    [Fact]
    public void A_descriptor_set_that_is_not_one_or_misses_an_import_is_a_format_error()
    {
        var missing = new FileDescriptorSet { File = { new FileDescriptorProto { Name = "a.proto", Dependency = { "missing.proto" } } } };

        Assert.Throws<FormatException>(() => GrpcSchema.FromDescriptorSet([0xFF, 0xFF, 0xFF]));
        var e = Assert.Throws<FormatException>(() => GrpcSchema.FromDescriptorSet(missing.ToByteArray()));
        Assert.Contains("missing.proto", e.Message);
    }

    [Fact]
    public void A_descriptor_set_that_imports_itself_in_a_loop_is_a_format_error()
    {
        var loop = new FileDescriptorSet { File = { new FileDescriptorProto { Name = "a.proto", Dependency = { "b.proto" } }, new FileDescriptorProto { Name = "b.proto", Dependency = { "a.proto" } } } };

        Assert.Throws<FormatException>(() => GrpcSchema.FromDescriptorSet(loop.ToByteArray()));
    }

    [Fact]
    public void An_HTTP_request_saves_and_hashes_as_before_gRPC_fields_and_all()
    {
        var http = new RequestDef { Name = "r", Url = "https://x" };
        var json = System.Text.Json.JsonSerializer.Serialize(http);

        Assert.DoesNotContain("Kind", json);
        Assert.DoesNotContain("Grpc", json);
    }

    [Fact]
    public void A_gRPC_request_keeps_its_fields_through_clone_and_copy()
    {
        var grpc = new RequestDef { Kind = RequestKind.Grpc, GrpcMethod = "p.S/M", GrpcMessage = "{}", GrpcDescriptorSet = "a.protoset" };

        var clone = grpc.Clone();
        var copy = new RequestDef();
        copy.CopyFrom(grpc);

        foreach (var r in new[] { clone, copy })
        {
            Assert.Equal(RequestKind.Grpc, r.Kind);
            Assert.Equal("p.S/M", r.GrpcMethod);
            Assert.Equal("{}", r.GrpcMessage);
            Assert.Equal("a.protoset", r.GrpcDescriptorSet);
        }
        Assert.Equal(grpc.ContentHash(), clone.ContentHash());
    }

    [Fact]
    public void A_gRPC_request_survives_saving_and_loading_data_json()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ghostman-grpc-{Guid.NewGuid():N}.json");
        try
        {
            var data = new AppData();
            var collection = new Collection { Name = "c" };
            collection.Requests.Add(new RequestDef { Kind = RequestKind.Grpc, Url = "grpc://h:1", GrpcMethod = "p.S/M", GrpcMessage = """{"a":1}""", GrpcDescriptorSet = "s.protoset" });
            data.Collections.Add(collection);

            new Storage.JsonAppDataStore(path, Ghostman.Tests.TestKeys.Fixed).Save(data);
            var loaded = new Storage.JsonAppDataStore(path, Ghostman.Tests.TestKeys.Fixed).Load().Collections[0].Requests[0];

            Assert.Equal(RequestKind.Grpc, loaded.Kind);
            Assert.Equal("p.S/M", loaded.GrpcMethod);
            Assert.Equal("""{"a":1}""", loaded.GrpcMessage);
            Assert.Equal("s.protoset", loaded.GrpcDescriptorSet);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Postman_export_leaves_gRPC_requests_out()
    {
        var collection = new Collection { Name = "c" };
        collection.Requests.Add(new RequestDef { Name = "http-one", Url = "https://x" });
        collection.Requests.Add(new RequestDef { Name = "grpc-one", Kind = RequestKind.Grpc, Url = "localhost:5001" });

        var json = PostmanExporter.Export(collection);

        Assert.Contains("http-one", json);
        Assert.DoesNotContain("grpc-one", json);
    }
}

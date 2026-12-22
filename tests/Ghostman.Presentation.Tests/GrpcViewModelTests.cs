using System.Text.Json.Nodes;
using Ghostman.Core.Grpc;
using Ghostman.Core.Models;
using Ghostman.Core.Tests;
using Ghostman.Core.Tests.GrpcTest;
using Ghostman.ViewModels;
using Google.Protobuf;
using Google.Protobuf.Reflection;

namespace Ghostman.Tests;

/// <summary>The gRPC tab's view model against an in-process gRPC server (ADR 0080).</summary>
public class GrpcViewModelTests(EchoGrpcServer server) : IClassFixture<EchoGrpcServer>
{
    readonly List<RequestDef> sent = new();

    GrpcViewModel Vm(RequestDef? request = null, Func<string, byte[]>? readFile = null, Func<Task<string?>>? ask = null,
        Dictionary<string, GrpcSchema>? cache = null, RequestSettings? settings = null, Func<RequestDef, AuthDef>? effectiveAuth = null) =>
        new(request ?? new RequestDef { Kind = RequestKind.Grpc, Url = "{{host}}" }, new GrpcHost(
            text => text.Replace("{{host}}", server.Url),
            _ => settings ?? new RequestSettings(),
            readFile ?? (_ => throw new IOException("no file")),
            ask ?? (() => Task.FromResult<string?>(null)),
            cache ?? new(),
            sent.Add,
            effectiveAuth));

    [Fact]
    public async Task Loading_the_schema_by_reflection_lists_the_methods_and_picks_the_first()
    {
        var vm = Vm();

        await vm.LoadSchemaCommand.ExecuteAsync(null);

        Assert.Contains("ghostman.test.Echo/Bidi", vm.Methods);
        Assert.Equal("ghostman.test.Echo/Unary", vm.SelectedMethod);
        Assert.Equal("Unary", vm.MethodKind);
        Assert.Equal("Server reflection", vm.SchemaSource);
    }

    [Fact]
    public async Task Invoke_shows_the_response_metadata_status_and_adds_to_history()
    {
        var vm = Vm();
        vm.SelectedMethod = "ghostman.test.Echo/Unary";
        vm.Message = """{ "text": "{{host}}", "count": 2 }""";
        vm.Metadata.Add(new KeyValue { Key = "x-echo", Value = "hi" });

        await vm.InvokeCommand.ExecuteAsync(null);

        var response = JsonNode.Parse(Assert.Single(vm.Responses))!;
        Assert.Equal(server.Url, response["text"]!.GetValue<string>());   // variables resolved in the message
        Assert.StartsWith("OK", vm.Status);
        Assert.False(vm.IsError);
        Assert.Contains(vm.ResponseMetadata, m => m.Key == "x-echo" && m.Value == "hi");
        Assert.Contains(vm.Trailers, m => m.Key == "x-trailer");
        Assert.Equal("{{host}}", Assert.Single(sent).Url);   // history keeps what was written
    }

    [Fact]
    public async Task Inherited_auth_is_sent_as_metadata_and_replaces_a_typed_authorization_row()
    {
        var request = new RequestDef { Kind = RequestKind.Grpc, Url = "{{host}}", GrpcMethod = "ghostman.test.Echo/Unary" };   // Auth: Inherit
        request.Headers.Add(new KeyValue { Key = "Authorization", Value = "Bearer typed" });
        var folderAuth = new AuthDef { Type = AuthType.Bearer, Token = "from-folder" };
        var vm = Vm(request, effectiveAuth: _ => folderAuth);

        await vm.InvokeCommand.ExecuteAsync(null);

        Assert.StartsWith("OK", vm.Status);
        Assert.Equal("Bearer from-folder", Assert.Single(vm.ResponseMetadata, m => m.Key == "x-authorization").Value);
    }

    [Fact]
    public async Task An_auth_kind_gRPC_cannot_carry_stops_the_call_with_a_message()
    {
        var request = new RequestDef { Kind = RequestKind.Grpc, Url = "{{host}}", GrpcMethod = "ghostman.test.Echo/Unary" };
        var vm = Vm(request);
        await vm.LoadSchemaCommand.ExecuteAsync(null);
        Assert.Null(vm.AuthWarning);

        request.Auth.Type = AuthType.Aws;
        await vm.InvokeCommand.ExecuteAsync(null);

        Assert.StartsWith("AWS Signature auth cannot be sent with gRPC", vm.AuthWarning);
        Assert.True(vm.IsError);
        Assert.Equal(vm.AuthWarning, vm.Status);
        Assert.Empty(sent);   // nothing went out
    }

    [Fact]
    public async Task A_bidirectional_call_stays_open_for_more_messages_until_End_stream()
    {
        var vm = Vm();
        await vm.LoadSchemaCommand.ExecuteAsync(null);
        vm.SelectedMethod = "ghostman.test.Echo/Bidi";
        vm.Message = """{ "text": "one" }""";

        var invoking = vm.InvokeCommand.ExecuteAsync(null);
        await Until(() => vm.IsStreamOpen && vm.Responses.Count == 1);
        vm.Message = """{ "text": "two" }""";
        await vm.SendMessageCommand.ExecuteAsync(null);
        await Until(() => vm.Responses.Count == 2);
        await vm.EndStreamCommand.ExecuteAsync(null);
        await invoking;

        Assert.Equal(["ONE", "TWO"], vm.Responses.Select(r => JsonNode.Parse(r)!["text"]!.GetValue<string>()));
        Assert.False(vm.IsCalling);
        Assert.StartsWith("OK", vm.Status);
    }

    [Fact]
    public async Task A_server_error_is_shown_as_an_error_status()
    {
        var vm = Vm();
        vm.SelectedMethod = "ghostman.test.Echo/Fail";

        await vm.InvokeCommand.ExecuteAsync(null);

        Assert.True(vm.IsError);
        Assert.Contains("NotFound", vm.Status);
        Assert.Contains("no such thing", vm.Status);
    }

    [Fact]
    public async Task An_unreachable_server_fails_to_load_the_schema_without_throwing()
    {
        var vm = Vm(new RequestDef { Kind = RequestKind.Grpc, Url = "grpc://127.0.0.1:1" });

        await vm.InvokeCommand.ExecuteAsync(null);

        Assert.True(vm.IsError);
        Assert.StartsWith("Could not load the schema", vm.Status);
    }

    [Fact]
    public async Task A_server_that_never_answers_stops_loading_the_schema_after_the_timeout()
    {
        using var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        silent.Start();   // accepts the connection (backlog) and never says a word
        var port = ((System.Net.IPEndPoint)silent.LocalEndpoint).Port;
        var vm = Vm(new RequestDef { Kind = RequestKind.Grpc, Url = $"grpc://127.0.0.1:{port}" }, settings: new RequestSettings { TimeoutSeconds = 1 });

        await vm.LoadSchemaCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal("Could not load the schema: no answer within 1 s", vm.SchemaStatus);
        Assert.False(vm.IsLoadingSchema);
    }

    [Fact]
    public async Task A_descriptor_set_is_read_through_the_host_and_shown_as_the_source()
    {
        var bytes = new FileDescriptorSet { File = { FileDescriptorProto.Parser.ParseFrom(EchoReflection.Descriptor.SerializedData) } }.ToByteArray();
        var request = new RequestDef { Kind = RequestKind.Grpc, Url = "grpc://unused:1" };
        var vm = Vm(request, path => path == "C:/schemas/echo.protoset" ? bytes : throw new IOException(path),
            () => Task.FromResult<string?>("C:/schemas/echo.protoset"));

        await vm.ChooseDescriptorSetCommand.ExecuteAsync(null);
        await vm.LoadSchemaCommand.ExecuteAsync(null);

        Assert.Equal("echo.protoset", vm.SchemaSource);
        Assert.Equal("C:/schemas/echo.protoset", request.GrpcDescriptorSet);
        Assert.Contains("ghostman.test.Echo/Mirror", vm.Methods);
        Assert.True(vm.UseReflectionCommand.CanExecute(null));
    }

    [Fact]
    public async Task Example_message_fills_the_message_for_the_selected_method()
    {
        var vm = Vm();
        vm.SelectedMethod = "ghostman.test.Echo/ClientStream";

        await vm.ExampleMessageCommand.ExecuteAsync(null);

        var example = JsonNode.Parse(vm.Message)!.AsObject();
        Assert.Equal(["text", "count"], example.Select(p => p.Key));
        Assert.Equal(vm.Message, vm.Request.GrpcMessage);
    }

    [Fact]
    public async Task A_schema_loaded_once_is_shared_through_the_cache()
    {
        var cache = new Dictionary<string, GrpcSchema>();
        await Vm(cache: cache).LoadSchemaCommand.ExecuteAsync(null);
        var cached = Assert.Single(cache).Value;
        var second = Vm(new RequestDef { Kind = RequestKind.Grpc, Url = "{{host}}", GrpcMethod = "ghostman.test.Echo/Unary" }, cache: cache);

        await second.ExampleMessageCommand.ExecuteAsync(null);

        Assert.Same(cached, Assert.Single(cache).Value);   // not loaded again
        Assert.NotEqual("", second.Message);
    }

    [Fact]
    public void A_gRPC_tab_has_the_gRPC_badge_and_editor_and_edits_its_request()
    {
        var tabs = new TabsViewModel((_, _) => Task.CompletedTask, Host());

        tabs.NewGrpcCommand.Execute(null);
        var tab = tabs.Selected;
        tab.Grpc!.Url = "localhost:5001";

        Assert.True(tab.IsGrpc);
        Assert.False(tab.IsHttp);
        Assert.Equal("gRPC", tab.Badge);
        Assert.Equal("gRPC", tab.Editor.Request.Badge);
        Assert.Same(tab.Grpc, tab.Grpc);
        Assert.Equal("localhost:5001", tab.Editor.Request.Url);
    }

    [Fact]
    public void An_HTTP_tab_has_no_gRPC_editor()
    {
        var tabs = new TabsViewModel((_, _) => Task.CompletedTask, Host());

        Assert.True(tabs.Selected.IsHttp);
        Assert.Null(tabs.Selected.Grpc);
    }

    TabHost Host() => new(() => null, () => Task.FromResult<string?>(null), (_, _) => false, () => 2, _ => null, _ => { },
        CreateGrpc: (_, request) => Vm(request));

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(25);
        Assert.True(condition());
    }
}

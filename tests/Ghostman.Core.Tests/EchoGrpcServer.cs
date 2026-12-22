using System.Net;
using Ghostman.Core.Tests.GrpcTest;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ghostman.Core.Tests;

/// <summary>A gRPC server with reflection on a loopback port, HTTP/2 without TLS (ADR 0080 tests).</summary>
public sealed class EchoGrpcServer : IAsyncLifetime
{
    WebApplication? app;

    /// <summary>http://127.0.0.1:port</summary>
    public string Url { get; private set; } = "";

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0, o => o.Protocols = HttpProtocols.Http2);
            // On a busy CI machine a request body can stall for longer than the 5 s grace period, and Kestrel then drops the connection.
            k.Limits.MinRequestBodyDataRate = null;
            k.Limits.MinResponseDataRate = null;
        });
        builder.Services.AddGrpc();
        builder.Services.AddGrpcReflection();
        app = builder.Build();
        app.MapGrpcService<EchoService>();
        app.MapGrpcReflectionService();
        await app.StartAsync();
        Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    }

    public async Task DisposeAsync()
    {
        if (app != null) await app.DisposeAsync();
    }

    sealed class EchoService : Echo.EchoBase
    {
        public override async Task<Pong> Unary(Ping request, ServerCallContext context)
        {
            var echo = context.RequestHeaders.GetValue("x-echo") ?? "";
            var headers = new Metadata { { "x-echo", echo } };
            // The auth a client sent, so tests can see it arrive (gRPC requests' auth, ADR 0080).
            if (context.RequestHeaders.GetValue("authorization") is { } authorization) headers.Add("x-authorization", authorization);
            await context.WriteResponseHeadersAsync(headers);
            context.ResponseTrailers.Add("x-trailer", "done");
            return new Pong { Text = request.Text, Index = request.Count };
        }

        public override async Task ServerStream(Ping request, IServerStreamWriter<Pong> responseStream, ServerCallContext context)
        {
            for (var i = 0; i < request.Count; i++)
                await responseStream.WriteAsync(new Pong { Text = request.Text, Index = i });
        }

        public override async Task<Pong> ClientStream(IAsyncStreamReader<Ping> requestStream, ServerCallContext context)
        {
            var texts = new List<string>();
            await foreach (var ping in requestStream.ReadAllAsync()) texts.Add(ping.Text);
            return new Pong { Text = string.Join(",", texts), Index = texts.Count };
        }

        public override async Task Bidi(IAsyncStreamReader<Ping> requestStream, IServerStreamWriter<Pong> responseStream, ServerCallContext context)
        {
            var i = 0;
            await foreach (var ping in requestStream.ReadAllAsync())
                await responseStream.WriteAsync(new Pong { Text = ping.Text.ToUpperInvariant(), Index = i++ });
        }

        public override Task<Pong> Fail(Ping request, ServerCallContext context) =>
            throw new RpcException(new Status(StatusCode.NotFound, "no such thing"), new Metadata { { "x-why", "because" } });

        public override async Task<Pong> Slow(Ping request, ServerCallContext context)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), context.CancellationToken);
            return new Pong();
        }

        public override Task<Everything> Mirror(Everything request, ServerCallContext context) => Task.FromResult(request);
    }
}

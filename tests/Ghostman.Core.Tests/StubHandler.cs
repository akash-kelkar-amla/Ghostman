using System.Net;
using System.Text;

namespace Ghostman.Tests;

/// <summary>Answers every request without a network, and records what was sent. The body is read before
/// <c>respond</c> runs, because the sender may dispose the request afterwards.</summary>
public sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Sent { get; } = [];
    /// <summary>One per request in <see cref="Sent"/>; empty when it had no content.</summary>
    public List<string> Bodies { get; } = [];

    public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : this((request, _) => respond(request)) { }

    public StubHandler(string json = "{}", HttpStatusCode status = HttpStatusCode.OK)
        : this((_, _) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") }) { }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
        lock (Sent)
        {
            Sent.Add(request);
            Bodies.Add(body);
        }
        return respond(request, body);
    }
}

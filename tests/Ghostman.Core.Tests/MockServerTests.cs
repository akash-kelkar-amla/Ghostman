using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Ghostman.Core.Mock;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

public class MockServerTests
{
    static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    static Collection SampleCollection()
    {
        var col = new Collection { Name = "Shop API" };

        var exact = new RequestDef
        {
            Name = "Get current user",
            Method = "GET",
            Url = "{{baseUrl}}/users/me",
        };
        exact.SavedResponses.Add(new SavedResponse { Name = "Me 200", Status = 200, Reason = "OK", Headers = "Content-Type: application/json\nX-Custom: yes\nContent-Length: 999\nTransfer-Encoding: chunked", Body = "{\"user\":\"me\"}" });

        var wildcard = new RequestDef
        {
            Name = "Get user by id",
            Method = "GET",
            Url = "https://api.example.com/users/:id",
        };
        wildcard.SavedResponses.Add(new SavedResponse { Name = "Not Found", Status = 404, Reason = "Not Found", Body = "{\"error\":\"missing\"}" });
        wildcard.SavedResponses.Add(new SavedResponse { Name = "Found", Status = 200, Reason = "OK", Headers = "Content-Type: application/json", Body = "{\"user\":\"id\"}" });
        wildcard.SavedResponses.Add(new SavedResponse { Name = "Rate Limited", Status = 429, Reason = "Too Many Requests", Body = "{\"error\":\"slow\"}" });

        var varSegment = new RequestDef
        {
            Name = "Get order",
            Method = "GET",
            Url = "{{baseUrl}}/orders/{{orderId}}",
        };
        varSegment.SavedResponses.Add(new SavedResponse { Name = "Order OK", Status = 200, Body = "{\"order\":1}" });

        var queryA = new RequestDef { Name = "Search v1", Method = "GET", Url = "/search?type=book" };
        queryA.SavedResponses.Add(new SavedResponse { Name = "Books", Status = 200, Body = "books" });

        var queryB = new RequestDef { Name = "Search v2", Method = "GET", Url = "/search?type=movie" };
        queryB.SavedResponses.Add(new SavedResponse { Name = "Movies", Status = 200, Body = "movies" });

        var noResp = new RequestDef { Name = "Unsaved", Method = "DELETE", Url = "/users/:id" };

        col.Requests.Add(exact);
        col.Requests.Add(wildcard);
        col.Requests.Add(varSegment);
        col.Requests.Add(queryA);
        col.Requests.Add(queryB);
        col.Requests.Add(noResp);
        return col;
    }

    [Fact]
    public void BuildRoutes_skips_requests_without_saved_responses_and_normalizes_paths()
    {
        var routes = MockMatcher.BuildRoutes(SampleCollection());

        Assert.Equal(5, routes.Count);
        Assert.Contains(routes, r => r.Method == "GET" && r.Path == "/users/me");
        Assert.Contains(routes, r => r.Method == "GET" && r.Path == "/users/:id");
        Assert.Contains(routes, r => r.Method == "GET" && r.Path == "/orders/{{orderId}}");
        Assert.DoesNotContain(routes, r => r.Method == "DELETE");
    }

    [Fact]
    public void Match_prefers_exact_path_over_wildcard_and_matches_var_segments()
    {
        var routes = MockMatcher.BuildRoutes(SampleCollection());

        var exact = MockMatcher.Match(routes, "GET", "/users/me");
        Assert.Equal("Get current user", exact!.Route.Request.Name);

        var wild = MockMatcher.Match(routes, "GET", "/users/42");
        Assert.Equal("Get user by id", wild!.Route.Request.Name);
        Assert.Equal("Found", wild.Response.Name); // first 2xx wins over leading 404

        var varSeg = MockMatcher.Match(routes, "GET", "/orders/99");
        Assert.Equal("Get order", varSeg!.Route.Request.Name);
    }

    [Fact]
    public void Match_breaks_ties_by_query_parameters()
    {
        var routes = MockMatcher.BuildRoutes(SampleCollection());

        Assert.Equal("Search v1", MockMatcher.Match(routes, "GET", "/search?type=book")!.Route.Request.Name);
        Assert.Equal("Search v2", MockMatcher.Match(routes, "GET", "/search?type=movie")!.Route.Request.Name);
    }

    [Fact]
    public void SelectResponse_honors_mock_headers_then_2xx_then_first()
    {
        var responses = SampleCollection().Requests.First(r => r.Name == "Get user by id").SavedResponses;

        Assert.Equal("Rate Limited", MockMatcher.SelectResponse(responses, new Dictionary<string, string> { ["x-mock-response-name"] = "rate limited" })!.Name);
        Assert.Equal("Not Found", MockMatcher.SelectResponse(responses, new Dictionary<string, string> { ["x-mock-response-code"] = "404" })!.Name);
        Assert.Equal("Found", MockMatcher.SelectResponse(responses)!.Name);

        var non2xx = new List<SavedResponse> { new() { Name = "Err", Status = 500 }, new() { Name = "Err2", Status = 400 } };
        Assert.Equal("Err", MockMatcher.SelectResponse(non2xx)!.Name);
    }

    [Fact]
    public void NotFoundJson_lists_known_routes()
    {
        var json = MockMatcher.NotFoundJson(MockMatcher.BuildRoutes(SampleCollection()));
        using var doc = JsonDocument.Parse(json);
        var routes = doc.RootElement.GetProperty("routes");
        Assert.Equal(5, routes.GetArrayLength());
    }

    [Fact]
    public async Task MockServer_serves_matched_responses_404_headers_reload_and_logs()
    {
        var col = SampleCollection();
        var port = FreePort();
        using var server = new MockServer(col);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        var hits = new System.Collections.Concurrent.ConcurrentQueue<MockHit>();
        server.HitRecorded += hits.Enqueue;

        server.Start(port);
        Assert.True(server.IsRunning);

        // Exact match with skipped hop-by-hop / Content-Length headers
        var me = await http.GetAsync("/users/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal("{\"user\":\"me\"}", await me.Content.ReadAsStringAsync());
        Assert.Equal("yes", me.Headers.GetValues("X-Custom").Single());

        // Header-selected status code
        using var req429 = new HttpRequestMessage(HttpMethod.Get, "/users/123");
        req429.Headers.Add(MockMatcher.ResponseCodeHeader, "429");
        var res429 = await http.SendAsync(req429);
        Assert.Equal((HttpStatusCode)429, res429.StatusCode);

        // 404 lists routes
        var res404 = await http.GetAsync("/nope");
        Assert.Equal(HttpStatusCode.NotFound, res404.StatusCode);
        Assert.Contains("/users/me", await res404.Content.ReadAsStringAsync());

        // Reload picks up newly added route without restart
        var ping = new RequestDef { Name = "Ping", Method = "GET", Url = "/ping" };
        ping.SavedResponses.Add(new SavedResponse { Name = "Pong", Status = 200, Body = "pong" });
        col.Requests.Add(ping);
        server.Reload();

        var pong = await http.GetAsync("/ping");
        Assert.Equal(HttpStatusCode.OK, pong.StatusCode);
        Assert.Equal("pong", await pong.Content.ReadAsStringAsync());

        // The hit is reported after the reply is written, so the last one can trail the client.
        Assert.True(SpinWait.SpinUntil(() => hits.Count == 4, TimeSpan.FromSeconds(5)));

        server.Stop();
        Assert.False(server.IsRunning);
    }

    [Fact]
    public void MockServer_reports_busy_port()
    {
        var port = FreePort();
        var col = SampleCollection();
        using var first = new MockServer(col);
        using var second = new MockServer(col);
        first.Start(port);

        Assert.Throws<InvalidOperationException>(() => second.Start(port));
    }

    [Fact]
    public void Collection_without_mock_omits_Mock_in_json()
    {
        var col = new Collection { Name = "Plain" };
        var json = JsonSerializer.Serialize(col);
        Assert.DoesNotContain("\"Mock\"", json);
    }
}

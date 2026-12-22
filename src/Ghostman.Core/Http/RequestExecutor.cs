using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Models;
using static Ghostman.Core.Variables.VariableResolver;

namespace Ghostman.Core.Http;

/// <summary>
/// Sends requests and reports failures as a result, never as an exception. The body is kept exactly as received; views format it.
/// Owns one HttpClient per redirect/TLS/proxy/certificate setting, all sharing one cookie jar (ADR 0023, 0076).
/// </summary>
public class RequestExecutor : IDisposable
{
    readonly HttpClientPool? pool;
    readonly HttpClient? customClient;

    public RequestExecutor() => pool = new HttpClientPool();

    protected virtual HttpMessageHandler CreateHandler(RequestSettings s, ICredentials? credentials)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = s.FollowRedirects,
            MaxAutomaticRedirections = MaxRedirects,
            CookieContainer = Cookies,
            UseCookies = true,
        };
        if (credentials != null) handler.Credentials = credentials;
        NetworkOptions.Apply(handler, s);   // proxy, client certificates, TLS trust (ADR 0076)
        return handler;
    }

    /// <summary>Sends everything through <paramref name="http"/> whatever the settings say (tests); the timeout still applies.</summary>
    public RequestExecutor(HttpClient http) => customClient = http;

    /// <summary>Cookies kept from responses and sent with later requests. In memory only.</summary>
    public System.Net.CookieContainer Cookies { get; } = new();

    /// <summary>
    /// Sends requests through a browser engine when a bot check blocks the direct send (ADR 0043); null sends everything
    /// directly. It reads <see cref="SettingsOption"/> from each message for the redirect and TLS settings.
    /// </summary>
    public HttpMessageHandler? Browser
    {
        get => browser;
        set
        {
            browser = value;
            var next = value == null ? null : new HttpClient(value, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            Interlocked.Exchange(ref browserClient, next)?.Dispose();
        }
    }
    HttpMessageHandler? browser;
    HttpClient? browserClient;

    public void Dispose()
    {
        pool?.Dispose();
        Interlocked.Exchange(ref browserClient, null)?.Dispose();
        GC.SuppressFinalize(this);
    }

    sealed class HttpClientPool : IDisposable
    {
        const int MaxNtlmClients = 32;
        public readonly record struct PoolKey(bool FollowRedirects, bool VerifyTls, string Network, string? User, string? Domain)
        {
            public bool IsNtlm => User != null || Domain != null;
        }

        public sealed class Lease(PoolKey key, string? pass, HttpClient client)
        {
            public PoolKey Key { get; } = key;
            public string? Pass { get; } = pass;
            public HttpClient Client { get; } = client;
            public int InFlight;
            public bool Retired;
        }

        readonly object sync = new();
        readonly Dictionary<PoolKey, Lease> entries = new();
        readonly LinkedList<Lease> ntlmOrder = new();
        bool disposed;

        public Lease Acquire(RequestSettings s, string? user, string? pass, string? domain, Func<RequestSettings, ICredentials?, HttpMessageHandler> createHandler)
        {
            var key = new PoolKey(s.FollowRedirects, s.VerifyTls, NetworkOptions.Fingerprint(s), user, domain);
            HttpClient? retiredToDispose = null;
            Lease? result;

            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, nameof(RequestExecutor));
                if (entries.TryGetValue(key, out var existing))
                {
                    if (existing.Pass == pass)
                    {
                        if (key.IsNtlm)
                        {
                            ntlmOrder.Remove(existing);
                            ntlmOrder.AddFirst(existing);
                        }
                        existing.InFlight++;
                        return existing;
                    }

                    entries.Remove(key);
                    if (key.IsNtlm) ntlmOrder.Remove(existing);
                    existing.Retired = true;
                    if (existing.InFlight == 0) retiredToDispose = existing.Client;
                }

                if (key.IsNtlm && ntlmOrder.Count >= MaxNtlmClients && ntlmOrder.Last is { Value: var oldest })
                {
                    ntlmOrder.RemoveLast();
                    entries.Remove(oldest.Key);
                    oldest.Retired = true;
                    if (oldest.InFlight == 0) retiredToDispose = oldest.Client;
                }

                var creds = key.IsNtlm ? new NetworkCredential(user, pass, domain) : null;
                var client = new HttpClient(createHandler(s, creds)) { Timeout = Timeout.InfiniteTimeSpan };
                result = new Lease(key, pass, client) { InFlight = 1 };
                entries[key] = result;
                if (key.IsNtlm) ntlmOrder.AddFirst(result);
            }

            retiredToDispose?.Dispose();
            return result;
        }

        public void Release(Lease lease)
        {
            bool disposeNow;
            lock (sync)
            {
                lease.InFlight--;
                disposeNow = lease.Retired && lease.InFlight == 0;
            }
            if (disposeNow) lease.Client.Dispose();
        }

        public void Dispose()
        {
            List<HttpClient> toDispose;
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                toDispose = new List<HttpClient>(entries.Count);
                foreach (var entry in entries.Values)
                {
                    entry.Retired = true;
                    if (entry.InFlight == 0) toDispose.Add(entry.Client);
                }
                entries.Clear();
                ntlmOrder.Clear();
            }
            foreach (var client in toDispose) client.Dispose();
        }
    }

    /// <summary>The settings a request is sent with, attached to each message for <see cref="Browser"/>.</summary>
    public static readonly HttpRequestOptionsKey<RequestSettings> SettingsOption = new("Ghostman.RequestSettings");

    /// <param name="progress">Told what arrives on a GraphQL subscription or a deferred query while it runs (ADR 0094). A
    /// subscription sent without it ends at the timeout, since nobody is there to stop it.</param>
    public async Task<ResponseResult> ExecuteAsync(RequestDef request, EnvironmentSet? env, RequestSettings? settings = null, CancellationToken ct = default,
        Action<StreamEvent>? progress = null)
    {
        settings = (settings ?? new()).For(request);   // the request's own Settings tab wins (ADR 0086)
        var sw = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (settings.TimeoutSeconds > 0) limit.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        Uri? sent = null;
        var leases = new List<HttpClientPool.Lease>();   // held to the end: a streamed answer is still read after it was sent
        try
        {
            if (ChosenFiles.FirstNotChosen(request, env, settings) is { } notChosen)
                return new(0, "", sw.ElapsedMilliseconds, 0, "", "",
                    $"Not sent: the file '{notChosen}' was not chosen on this computer. Choose it again with the file button to upload it.");
            if (GraphQLPayload.IsSubscription(request, env))
                return await new GraphQLSubscription(Client(), request, env, limit, ct, progress).RunAsync(async r =>
                {
                    sent = r.RequestMessage?.RequestUri;
                    return Result(r, await Read(r), false);
                });

            // A persisted query goes as its hash first, and in full only when the server does not know it. With files the
            // hash alone would upload them twice.
            var step = request.IsGraphQL && request.GraphQLPersisted && request.GraphQLFiles.Count == 0 ? GraphQLPersistStep.HashOnly : GraphQLPersistStep.HashAndQuery;
            var result = await Attempt(step);
            if (step == GraphQLPersistStep.HashOnly && result.Body.Contains("PersistedQueryNot", StringComparison.Ordinal))
                result = await Attempt(result.Body.Contains("PersistedQueryNotSupported", StringComparison.Ordinal) ? GraphQLPersistStep.QueryOnly : GraphQLPersistStep.HashAndQuery);
            return result;
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            var error = ct.IsCancellationRequested ? "Request cancelled." : $"No response within {settings.TimeoutSeconds} s. Change the timeout in {(request.TimeoutSeconds != null ? "the request's Settings tab" : "Settings")}.";
            return new(0, "", sw.ElapsedMilliseconds, 0, "", "", error);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException
                                 or FormatException or IOException or UnauthorizedAccessException
                                 or NotSupportedException or ArgumentException or WebSocketException)   // a bad URL or path must never end the app (#113, #114)
        {
            return new(0, "", sw.ElapsedMilliseconds, 0, "", "", Explain(e), ErrorDetail: Detail(e));
        }
        finally
        {
            foreach (var lease in leases) pool!.Release(lease);
        }

        async Task<ResponseResult> Attempt(GraphQLPersistStep step)
        {
            using var message = RequestBuilder.Build(request, env, step);   // disposing it also releases any uploaded file streams
            sent = message.RequestUri!;
            var host = sent.Host;
            // The browser engine cannot use a manual proxy or a client certificate (ADR 0076).
            var browserOn = browserClient != null && settings.BrowserFallback && !settings.NeedsDirectSend(host);
            var viaBrowser = browserOn && IsBrowserHost(settings, host);
            using var res = await Send(message, viaBrowser);
            if (!viaBrowser && request.Auth.Type == AuthType.Digest && !request.Auth.DigestDisableRetry && res.StatusCode == HttpStatusCode.Unauthorized)
            {
                var digestHeader = FindDigestChallenge(res);
                if (digestHeader != null)
                {
                    using var digestMsg = RequestBuilder.Build(request, env, step);
                    if (AuthSigner.TryApplyDigest(digestMsg, request.Auth, env, digestHeader))
                    {
                        using var digestRes = await Send(digestMsg, false);
                        var digestBytes = await Read(digestRes);
                        return Result(digestRes, digestBytes, false);
                    }
                }
            }
            var bytes = await Read(res);
            if (viaBrowser || !BotCheck.IsChallenge(res, bytes)) return Result(res, bytes, viaBrowser);
            if (!browserOn) return Result(res, bytes, false) with { BotCheckBlocked = true }; // shown as the check page, with a notice why

            // Blocked at the edge, so the API never saw it: resending is safe for any method. The first message's
            // content is spent, so the request is built again.
            var hosts = settings.BrowserHosts;
            lock (hosts) if (!hosts.Contains(host, StringComparer.OrdinalIgnoreCase)) hosts.Add(host);
            using var again = RequestBuilder.Build(request, env, step);
            using var retried = await Send(again, true);
            return Result(retried, await Read(retried), true);
        }

        async Task<HttpResponseMessage> Send(HttpRequestMessage message, bool viaBrowser)
        {
            if (viaBrowser)
            {
                message.Options.Set(SettingsOption, settings);
                return await browserClient!.SendAsync(message, limit.Token);
            }
            // A GraphQL answer may come in parts (@defer), shown as they arrive.
            return await Client().SendAsync(AddDefaultHeaders(message, request), request.IsGraphQL ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, limit.Token);
        }

        HttpClient Client()
        {
            if (customClient != null) return customClient;
            var isNtlm = request.Auth.Type == AuthType.Ntlm;
            var lease = pool!.Acquire(
                settings,
                isNtlm ? Resolve(request.Auth.User, env) : null,
                isNtlm ? Resolve(request.Auth.Pass, env) : null,
                isNtlm ? Resolve(request.Auth.NtlmDomain, env) : null,
                CreateHandler);
            leases.Add(lease);
            return lease.Client;
        }

        async Task<byte[]> Read(HttpResponseMessage res) =>
            request.IsGraphQL && GraphQLIncremental.Boundary(res.Content.Headers.ContentType) is { } boundary
                ? await GraphQLIncremental.ReadAsync(await res.Content.ReadAsStreamAsync(limit.Token), boundary, progress, limit.Token)
                : await res.Content.ReadAsByteArrayAsync(limit.Token);

        static string? FindDigestChallenge(HttpResponseMessage res) =>
            res.Headers.TryGetValues("WWW-Authenticate", out var values)
                ? values.FirstOrDefault(v => v.TrimStart().StartsWith("Digest ", StringComparison.OrdinalIgnoreCase))
                : null;

        // One line per header value: joining would garble values that contain commas (Set-Cookie expiry dates).
        ResponseResult Result(HttpResponseMessage res, byte[] bytes, bool viaBrowser)
        {
            if (!viaBrowser && settings.FollowRedirects && UnfollowedRedirect(res) is { } next)
                return new(0, "", sw.ElapsedMilliseconds, 0, "", "", $"Exceeded {MaxRedirects} redirects. Probably stuck in a redirect loop: {next}");
            var final = res.RequestMessage?.RequestUri;
            return new((int)res.StatusCode, res.ReasonPhrase ?? "", sw.ElapsedMilliseconds, bytes.Length, FormatHeaders(res.Headers, res.Content.Headers),
                Decode(bytes, res.Content.Headers.ContentType?.CharSet), null, viaBrowser,
                RedirectedTo: final != null && final != sent ? final.AbsoluteUri : null);
        }
    }

    /// <summary>Redirects followed before giving up, like Postman's default (#54).</summary>
    public const int MaxRedirects = 10;

    // A redirect the handler would have followed but did not, so the limit was hit. The handler does not follow
    // https -> http or non-http targets; those are returned as they are.
    // ponytail: inferred from the last response, no hop count; a counting handler if redirects ever need a setting.
    static Uri? UnfollowedRedirect(HttpResponseMessage res)
    {
        if ((int)res.StatusCode is not (300 or 301 or 302 or 303 or 307 or 308) || res.Headers.Location is not { } location
            || res.RequestMessage?.RequestUri is not { } from) return null;
        var next = location.IsAbsoluteUri ? location : new Uri(from, location);
        var followable = next.Scheme == Uri.UriSchemeHttps || next.Scheme == Uri.UriSchemeHttp && from.Scheme == Uri.UriSchemeHttp;
        return followable ? next : null;
    }

    /// <summary>
    /// The plain-language text for a send failure (#59). A TLS handshake that failed for any reason but the certificate
    /// (whose own text is readable) almost always means the server speaks plain HTTP on that port.
    /// </summary>
    // ponytail: both failures are an AuthenticationException with no other difference, so the certificate one is told
    // apart by its (English, runtime) text; a localised runtime would show the plain-language text for both.
    static string Explain(Exception e) =>
        e is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError, InnerException: { } inner }
        && !inner.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase)
            ? "Could not make a secure (HTTPS) connection: the server may not speak TLS on this port. Try http:// instead."
            : e.InnerException?.Message ?? e.Message;

    // Every message in the exception chain, for the status tooltip.
    static string Detail(Exception e)
    {
        var parts = new List<string>();
        for (Exception? x = e; x != null; x = x.InnerException) parts.Add(x.Message);
        return string.Join(" -> ", parts.Distinct());
    }

    /// <summary>What Ghostman sends as its User-Agent unless the request sets one.</summary>
    public static readonly string UserAgent = $"Ghostman/{typeof(RequestExecutor).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"}";

    // Like Postman, a User-Agent and Accept: */* go with every request that does not set its own (#36): some APIs
    // (api.github.com) refuse a request without a User-Agent. Accept-Encoding comes from the handler's decompression.
    // Added here, not in RequestBuilder, so the code dialog shows only what the user set, as Postman's snippets do.
    static HttpRequestMessage AddDefaultHeaders(HttpRequestMessage message, RequestDef request)
    {
        if (!message.Headers.Contains("User-Agent")) message.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        if (!message.Headers.Contains("Accept")) message.Headers.TryAddWithoutValidation("Accept", request.IsGraphQL ? GraphQLAccept(request) : "*/*");
        // Apollo Server refuses a GET or an upload without this: it takes them for a cross-site form.
        if (request.IsGraphQL && (request.Method == "GET" || message.Content is MultipartContent) && !message.Headers.Contains("GraphQL-Require-Preflight"))
            message.Headers.TryAddWithoutValidation("Apollo-Require-Preflight", "true");
        return message;
    }

    // Both names of the multipart answer: servers send it only to a client that asks for the version they speak.
    static string GraphQLAccept(RequestDef r) =>
        (r.GraphQLQuery?.Contains("@defer") == true || r.GraphQLQuery?.Contains("@stream") == true ? "multipart/mixed;deferSpec=20220824, multipart/mixed, " : "")
        + "application/graphql-response+json, application/json;q=0.9, */*;q=0.8";

    static bool IsBrowserHost(RequestSettings settings, string host)
    {
        lock (settings.BrowserHosts) return settings.BrowserHosts.Contains(host, StringComparer.OrdinalIgnoreCase);
    }

    internal static string FormatHeaders(HttpResponseHeaders responseHeaders, HttpContentHeaders contentHeaders)
    {
        var sb = new StringBuilder();
        Append(responseHeaders, sb);
        Append(contentHeaders, sb);
        return sb.ToString();

        static void Append(HttpHeaders headers, StringBuilder sb)
        {
            foreach (var h in headers)
            {
                foreach (var v in h.Value)
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(h.Key).Append(": ").Append(v);
                }
            }
        }
    }

    static RequestExecutor() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);   // windows-1252 and friends

    /// <summary>Decodes with the Content-Type charset (UTF-8 when missing or unknown); a byte order mark wins and is dropped.</summary>
    public static string Decode(byte[] bytes, string? charset)
    {
        var trimmed = charset?.Trim('"', ' ');
        if (string.IsNullOrEmpty(trimmed) ||
            trimmed.Equals("utf-8", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("utf8", StringComparison.OrdinalIgnoreCase))
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            return Encoding.UTF8.GetString(bytes);
        }

        var encoding = Encoding.UTF8;
        try { encoding = Encoding.GetEncoding(trimmed); }
        catch (ArgumentException) { }
        using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

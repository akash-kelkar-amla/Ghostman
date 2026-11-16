using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <summary>
/// Sends requests and reports failures as a result, never as an exception. The body is kept exactly as received; views format it.
/// Owns one HttpClient per redirect/TLS setting, all sharing one cookie jar (ADR 0023).
/// </summary>
public class RequestExecutor
{
    readonly Func<RequestSettings, HttpClient> clientFor;
    readonly Dictionary<(bool, bool), HttpClient> clients = new();

    public RequestExecutor()
    {
        clientFor = s =>
        {
            var key = (s.FollowRedirects, s.VerifyTls);
            lock (clients)
            {
                if (clients.TryGetValue(key, out var client)) return client;
                var handler = new HttpClientHandler
                {
                    AutomaticDecompression = System.Net.DecompressionMethods.All,
                    AllowAutoRedirect = key.FollowRedirects,
                    CookieContainer = Cookies,
                    UseCookies = true,
                };
                if (!key.VerifyTls) handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                return clients[key] = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };   // the timeout is a token, see ExecuteAsync
            }
        };
    }

    /// <summary>Sends everything through <paramref name="http"/> whatever the settings say (tests); the timeout still applies.</summary>
    public RequestExecutor(HttpClient http) => clientFor = _ => http;

    /// <summary>Cookies kept from responses and sent with later requests. In memory only.</summary>
    public System.Net.CookieContainer Cookies { get; } = new();

    public async Task<ResponseResult> ExecuteAsync(RequestDef request, EnvironmentSet? env, RequestSettings? settings = null, CancellationToken ct = default)
    {
        settings ??= new();
        var sw = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (settings.TimeoutSeconds > 0) limit.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            using var message = RequestBuilder.Build(request, env);   // disposing it also releases any uploaded file streams
            using var res = await clientFor(settings).SendAsync(message, limit.Token);
            var bytes = await res.Content.ReadAsByteArrayAsync(limit.Token);
            // One line per value: joining would garble values that contain commas (Set-Cookie expiry dates).
            var headers = FormatHeaders(res.Headers, res.Content.Headers);
            return new((int)res.StatusCode, res.ReasonPhrase ?? "", sw.ElapsedMilliseconds, bytes.Length, headers,
                Decode(bytes, res.Content.Headers.ContentType?.CharSet), null);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            var error = ct.IsCancellationRequested ? "Request cancelled." : $"No response within {settings.TimeoutSeconds} s. Change the timeout in Settings.";
            return new(0, "", sw.ElapsedMilliseconds, 0, "", "", error);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException
                                 or FormatException or IOException or UnauthorizedAccessException
                                 or NotSupportedException or ArgumentException)   // a bad URL or path must never end the app (#113, #114)
        {
            return new(0, "", sw.ElapsedMilliseconds, 0, "", "", e.InnerException?.Message ?? e.Message);
        }
    }

    static string FormatHeaders(HttpResponseHeaders responseHeaders, HttpContentHeaders contentHeaders)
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

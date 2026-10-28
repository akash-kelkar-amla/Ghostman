using System.Diagnostics;
using System.Text;
using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <summary>Sends requests and reports failures as a result, never as an exception. The body is kept exactly as received; views format it.</summary>
public class RequestExecutor(HttpClient http)
{
    public async Task<ResponseResult> ExecuteAsync(RequestDef request, EnvironmentSet? env, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var message = RequestBuilder.Build(request, env);   // disposing it also releases any uploaded file streams
            using var res = await http.SendAsync(message, ct);
            var bytes = await res.Content.ReadAsByteArrayAsync(ct);
            var headers = string.Join("\n", res.Headers.Concat(res.Content.Headers).Select(h => $"{h.Key}: {string.Join(", ", h.Value)}"));
            return new((int)res.StatusCode, res.ReasonPhrase ?? "", sw.ElapsedMilliseconds, bytes.Length, headers,
                Decode(bytes, res.Content.Headers.ContentType?.CharSet), null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException
                                 or FormatException or IOException or UnauthorizedAccessException)
        {
            return new(0, "", sw.ElapsedMilliseconds, 0, "", "", e.InnerException?.Message ?? e.Message);
        }
    }

    static RequestExecutor() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);   // windows-1252 and friends

    /// <summary>Decodes with the Content-Type charset (UTF-8 when missing or unknown); a byte order mark wins and is dropped.</summary>
    public static string Decode(byte[] bytes, string? charset)
    {
        var encoding = Encoding.UTF8;
        try { if (!string.IsNullOrWhiteSpace(charset)) encoding = Encoding.GetEncoding(charset.Trim('"', ' ')); }
        catch (ArgumentException) { }
        using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

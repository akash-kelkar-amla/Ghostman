using System.Text;

namespace Ghostman.Core.Http;

/// <summary>Recognises a bot-check challenge page (Cloudflare) that a non-browser client cannot pass (ADR 0043).</summary>
public static class BotCheck
{
    /// <summary>
    /// True for Cloudflare's documented <c>cf-mitigated: challenge</c> header, or a Cloudflare 403/503 whose body carries
    /// the challenge script's marker (<c>_cf_chl_opt</c>).
    /// </summary>
    public static bool IsChallenge(HttpResponseMessage res, byte[] body)
    {
        if (res.Headers.TryGetValues("cf-mitigated", out var mitigated) && mitigated.Any(v => v.Equals("challenge", StringComparison.OrdinalIgnoreCase)))
            return true;
        var code = (int)res.StatusCode;
        if (code != 403 && code != 503) return false;
        if (!res.Headers.Server.Any(p => p.Product?.Name.Equals("cloudflare", StringComparison.OrdinalIgnoreCase) == true)) return false;
        return Encoding.UTF8.GetString(body).Contains("_cf_chl_opt", StringComparison.Ordinal);
    }
}

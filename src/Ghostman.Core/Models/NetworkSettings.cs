using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

/// <summary>Which proxy requests go through (ADR 0076). System follows the operating system and HTTP(S)_PROXY.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProxyMode { System, None, Manual }

/// <summary>The proxy every request goes through (ADR 0076). Defaults to the system proxy, as before.</summary>
public class ProxySettings
{
    public ProxyMode Mode { get; set; } = ProxyMode.System;
    /// <summary>The proxy for Manual, e.g. http://127.0.0.1:8888 (a missing scheme means http).</summary>
    public string Url { get; set; } = "";
    /// <summary>Hosts sent directly in Manual mode; * matches any part of a name (*.example.com).</summary>
    public List<string> Bypass { get; set; } = [];
    public string User { get; set; } = "";
    /// <summary>Encrypted at rest by Secrets.Transform.</summary>
    public string Password { get; set; } = "";
}

/// <summary>A certificate presented to hosts that ask for one (mTLS, ADR 0076): a PFX file, or a PEM certificate and key.</summary>
public class ClientCertificate
{
    /// <summary>The host it is for: api.example.com, or *.example.com for every subdomain.</summary>
    public string Host { get; set; } = "";
    public string PfxPath { get; set; } = "";
    public string CrtPath { get; set; } = "";
    public string KeyPath { get; set; } = "";
    /// <summary>Of the PFX or the encrypted key; encrypted at rest by Secrets.Transform.</summary>
    public string Passphrase { get; set; } = "";

    /// <summary>True when this certificate is for <paramref name="host"/> (case-insensitive; *. matches any subdomain).</summary>
    public bool Matches(string host)
    {
        var pattern = Host.Trim();
        if (pattern.StartsWith("*.", StringComparison.Ordinal))
            return host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase);
        return pattern.Length > 0 && string.Equals(host, pattern, StringComparison.OrdinalIgnoreCase);
    }
}

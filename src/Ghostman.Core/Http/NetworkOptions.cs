using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <summary>Proxy, client certificates and custom CAs on a handler (ADR 0076).</summary>
public static class NetworkOptions
{
    /// <summary>
    /// Identifies the proxy, certificate and CA settings, for the client pool: "" for the defaults. A hash, so the
    /// secrets in it are never kept in clear.
    /// </summary>
    public static string Fingerprint(RequestSettings s)
    {
        var p = s.Proxy;
        if (p.Mode == ProxyMode.System && s.ClientCertificates.Count == 0 && s.CaCertificatePaths.Count == 0) return "";
        var text = new StringBuilder().Append(p.Mode).Append('\n').Append(p.Url).Append('\n').AppendJoin(',', p.Bypass)
            .Append('\n').Append(p.User).Append('\n').Append(p.Password);
        foreach (var c in s.ClientCertificates)
            text.Append('\n').Append(c.Host).Append('|').Append(c.PfxPath).Append('|').Append(c.CrtPath).Append('|').Append(c.KeyPath).Append('|').Append(c.Passphrase);
        text.Append('\n').AppendJoin('|', s.CaCertificatePaths);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>
    /// Sets the handler's proxy, client certificate and CA trust. Throws <see cref="IOException"/> naming the file
    /// when a certificate cannot be read, and <see cref="UriFormatException"/> for a bad proxy URL.
    /// </summary>
    // ponytail: certificate files are read once per client; a file replaced under the same path is picked up when a
    // setting changes or the app restarts.
    public static void Apply(SocketsHttpHandler handler, RequestSettings s)
    {
        switch (s.Proxy.Mode)
        {
            case ProxyMode.None:
                handler.UseProxy = false;
                break;
            case ProxyMode.Manual:
                handler.Proxy = CreateProxy(s.Proxy);
                handler.UseProxy = true;
                break;
        }

        var certs = s.ClientCertificates.Where(c => c.Host.Trim() != "").Select(c => (Entry: c, Cert: Load(c))).ToList();
        if (certs.Count > 0)
            handler.SslOptions.LocalCertificateSelectionCallback = (_, targetHost, _, _, _) =>
                certs.FirstOrDefault(c => c.Entry.Matches(targetHost)).Cert!;

        if (!s.VerifyTls)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            return;
        }
        if (s.CaCertificatePaths.Count == 0) return;
        var roots = new X509Certificate2Collection();
        foreach (var path in s.CaCertificatePaths.Where(p => p.Trim() != ""))
            roots.AddRange(LoadCa(path.Trim()));
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, chain, errors) => TrustedWith(roots, cert, chain, errors);
    }

    /// <summary>
    /// Accepts what the system accepts, and a chain that only failed because its root is one of <paramref name="roots"/>.
    /// A name mismatch or a missing certificate is never accepted.
    /// </summary>
    public static bool TrustedWith(X509Certificate2Collection roots, X509Certificate? cert, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None) return true;
        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || cert == null) return false;
        using var custom = new X509Chain();
        custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;   // as HttpClient's default; internal CAs rarely publish CRLs
        custom.ChainPolicy.CustomTrustStore.AddRange(roots);
        if (chain != null)
            foreach (var element in chain.ChainElements) custom.ChainPolicy.ExtraStore.Add(element.Certificate);   // the intermediates
        return custom.Build(cert as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(cert.GetRawCertData()));
    }

    static WebProxy CreateProxy(ProxySettings p)
    {
        var url = p.Url.Trim();
        if (url == "") throw new UriFormatException("Manual proxy is on but has no URL. Set one in Settings > Proxy.");
        if (!url.Contains("://", StringComparison.Ordinal)) url = "http://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) throw new UriFormatException($"The proxy URL is not valid: {p.Url}");
        return new WebProxy(uri)
        {
            BypassList = p.Bypass.Where(b => b.Trim() != "").Select(BypassRegex).ToArray(),
            Credentials = p.User.Trim() != "" ? new NetworkCredential(p.User, p.Password) : null,
        };
    }

    /// <summary>A bypass host pattern (*.example.com) as the regex WebProxy matches against "scheme://host[:port]".</summary>
    public static string BypassRegex(string pattern) =>
        "^[a-z][a-z0-9+.-]*://" + Regex.Escape(pattern.Trim()).Replace("\\*", "[^/]*") + "(:[0-9]+)?$";

    static X509Certificate2 Load(ClientCertificate c)
    {
        var path = c.PfxPath.Trim() != "" ? c.PfxPath.Trim() : c.CrtPath.Trim();
        if (path == "") throw new IOException($"The client certificate for {c.Host} has no file. Set one in Settings > Certificates.");
        try
        {
            if (c.PfxPath.Trim() != "") return X509CertificateLoader.LoadPkcs12FromFile(path, NullIfEmpty(c.Passphrase));
            var key = c.KeyPath.Trim() != "" ? c.KeyPath.Trim() : null;
            using var pem = c.Passphrase != ""
                ? X509Certificate2.CreateFromEncryptedPemFile(path, c.Passphrase, key)
                : X509Certificate2.CreateFromPemFile(path, key);
            // A key loaded from PEM is ephemeral, which Windows' TLS (SChannel) cannot use; a PFX round trip makes it usable.
            return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new IOException($"Could not load the client certificate {path}: {e.Message}");
        }
    }

    static X509Certificate2Collection LoadCa(string path)
    {
        try
        {
            var found = new X509Certificate2Collection();
            found.ImportFromPemFile(path);
            if (found.Count == 0) found.Add(X509CertificateLoader.LoadCertificateFromFile(path));   // a DER file
            return found;
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new IOException($"Could not load the CA certificate {path}: {e.Message}");
        }
    }

    static string? NullIfEmpty(string s) => s == "" ? null : s;
}

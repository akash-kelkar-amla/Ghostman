using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Ghostman.Tests;

/// <summary>Proxy, client certificates and custom CA (ADR 0076).</summary>
public sealed class NetworkOptionsTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-net-{Guid.NewGuid():N}");

    public NetworkOptionsTests() => Directory.CreateDirectory(dir);

    public void Dispose() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    // ---- test certificates ----

    static X509Certificate2 Ca(string name)
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>A leaf signed by <paramref name="ca"/>, with its key, usable by SChannel (a PFX round trip).</summary>
    static X509Certificate2 Leaf(X509Certificate2 ca, string name, bool server)
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2")], false));
        if (server)
        {
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Loopback);
            req.CertificateExtensions.Add(san.Build());
        }
        var serial = RandomNumberGenerator.GetBytes(8);
        using var signed = req.Create(ca, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(10), serial);
        using var withKey = signed.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    string WritePem(string name, X509Certificate2 cert)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, cert.ExportCertificatePem());
        return path;
    }

    // ---- fingerprint and pool ----

    [Fact]
    public void Fingerprint_Defaults_IsEmpty()
    {
        Assert.Equal("", NetworkOptions.Fingerprint(new RequestSettings()));
    }

    [Fact]
    public void Fingerprint_ChangesWithEachSetting_AndNeverHoldsSecretsInClear()
    {
        var variants = new List<RequestSettings>
        {
            new() { Proxy = { Mode = ProxyMode.None } },
            new() { Proxy = { Mode = ProxyMode.Manual, Url = "http://p:1" } },
            new() { Proxy = { Mode = ProxyMode.Manual, Url = "http://p:1", Password = "secret-pw" } },
            new() { Proxy = { Mode = ProxyMode.Manual, Url = "http://p:1", Bypass = ["a"] } },
            new() { ClientCertificates = [new() { Host = "h", PfxPath = "c.pfx" }] },
            new() { ClientCertificates = [new() { Host = "h", PfxPath = "c.pfx", Passphrase = "secret-pass" }] },
            new() { CaCertificatePaths = ["ca.pem"] },
        };

        var prints = variants.Select(NetworkOptions.Fingerprint).ToList();

        Assert.Equal(prints.Count, prints.Distinct().Count());
        Assert.All(prints, p => Assert.DoesNotContain("secret", p, StringComparison.OrdinalIgnoreCase));
    }

    sealed class CountingExecutor : RequestExecutor
    {
        public int Handlers;

        protected override HttpMessageHandler CreateHandler(RequestSettings s, ICredentials? credentials)
        {
            Handlers++;
            return new Stub();
        }

        sealed class Stub : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    [Fact]
    public async Task Executor_ProxySettingChanged_UsesANewClient()
    {
        using var ex = new CountingExecutor();
        var s = new RequestSettings();
        var req = new RequestDef { Url = "http://x.test" };

        await ex.ExecuteAsync(req, null, s);
        await ex.ExecuteAsync(req, null, s);
        s.Proxy.Mode = ProxyMode.None;
        await ex.ExecuteAsync(req, null, s);

        Assert.Equal(2, ex.Handlers);
    }

    // ---- proxy ----

    [Fact]
    public void Apply_System_KeepsTheDefaultProxy()
    {
        using var h = new SocketsHttpHandler();
        NetworkOptions.Apply(h, new RequestSettings());

        Assert.True(h.UseProxy);
        Assert.Null(h.Proxy);
    }

    [Fact]
    public void Apply_None_TurnsTheProxyOff()
    {
        using var h = new SocketsHttpHandler();
        NetworkOptions.Apply(h, new RequestSettings { Proxy = { Mode = ProxyMode.None } });

        Assert.False(h.UseProxy);
    }

    [Fact]
    public void Apply_Manual_UsesTheUrlCredentialsAndBypassList()
    {
        using var h = new SocketsHttpHandler();
        NetworkOptions.Apply(h, new RequestSettings
        {
            Proxy = { Mode = ProxyMode.Manual, Url = "127.0.0.1:8888", User = "u", Password = "p", Bypass = ["localhost", "*.corp.test"] },
        });

        var proxy = Assert.IsType<WebProxy>(h.Proxy);
        Assert.Equal(new Uri("http://127.0.0.1:8888/"), proxy.Address);
        Assert.Equal("u", proxy.Credentials!.GetCredential(proxy.Address!, "Basic")!.UserName);
        Assert.True(proxy.IsBypassed(new Uri("http://localhost:5000/a")));
        Assert.True(proxy.IsBypassed(new Uri("https://api.corp.test/a")));
        Assert.False(proxy.IsBypassed(new Uri("https://corp.test.evil.example/a")));
        Assert.False(proxy.IsBypassed(new Uri("https://example.com/")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://")]
    public async Task Execute_ManualProxyWithoutAValidUrl_FailsWithAPlainMessage(string url)
    {
        using var ex = new RequestExecutor();
        var r = await ex.ExecuteAsync(new RequestDef { Url = "http://x.test" }, null,
            new RequestSettings { Proxy = { Mode = ProxyMode.Manual, Url = url } });

        Assert.Contains("proxy", r.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Execute_ManualProxy_SendsTheRequestThroughIt()
    {
        await using var proxy = WebApplication.CreateBuilder(["--urls=http://127.0.0.1:0"]).Build();
        proxy.Run(ctx => ctx.Response.WriteAsync("via proxy for " + ctx.Request.Host));   // a stand-in: answers itself
        await proxy.StartAsync();

        using var ex = new RequestExecutor();
        var r = await ex.ExecuteAsync(new RequestDef { Url = "http://ghostman-proxy.test/hello" }, null,
            new RequestSettings { Proxy = { Mode = ProxyMode.Manual, Url = proxy.Urls.First() } });

        Assert.Null(r.Error);
        Assert.Equal("via proxy for ghostman-proxy.test", r.Body);
    }

    [Fact]
    public void NeedsDirectSend_ManualProxyOrMatchingCertificate()
    {
        Assert.False(new RequestSettings().NeedsDirectSend("a.test"));
        Assert.True(new RequestSettings { Proxy = { Mode = ProxyMode.Manual } }.NeedsDirectSend("a.test"));
        var withCert = new RequestSettings { ClientCertificates = [new() { Host = "*.a.test" }] };
        Assert.True(withCert.NeedsDirectSend("api.a.test"));
        Assert.False(withCert.NeedsDirectSend("b.test"));
    }

    // ---- client certificates ----

    [Theory]
    [InlineData("api.example.com", "api.example.com", true)]
    [InlineData("API.Example.com", "api.example.com", true)]
    [InlineData("api.example.com", "other.example.com", false)]
    [InlineData("*.example.com", "api.example.com", true)]
    [InlineData("*.example.com", "a.b.example.com", true)]
    [InlineData("*.example.com", "example.com", false)]
    [InlineData("*.example.com", "badexample.com", false)]
    [InlineData("", "api.example.com", false)]
    public void Matches_HostPattern(string pattern, string host, bool expected)
    {
        Assert.Equal(expected, new ClientCertificate { Host = pattern }.Matches(host));
    }

    [Fact]
    public async Task Execute_UnreadableCertificateFile_FailsNamingTheFile()
    {
        var missing = Path.Combine(dir, "missing.pfx");
        using var ex = new RequestExecutor();
        var r = await ex.ExecuteAsync(new RequestDef { Url = "https://x.test" }, null,
            new RequestSettings { ClientCertificates = [new() { Host = "x.test", PfxPath = missing }] });

        Assert.Contains(missing, r.Error);
    }

    [Fact]
    public void Apply_WrongPfxPassphrase_FailsNamingTheFile()
    {
        using var ca = Ca("Ghostman Test CA");
        using var leaf = Leaf(ca, "client", server: false);
        var pfx = Path.Combine(dir, "client.pfx");
        File.WriteAllBytes(pfx, leaf.Export(X509ContentType.Pkcs12, "right"));
        using var h = new SocketsHttpHandler();

        var e = Assert.Throws<IOException>(() => NetworkOptions.Apply(h,
            new RequestSettings { ClientCertificates = [new() { Host = "x", PfxPath = pfx, Passphrase = "wrong" }] }));

        Assert.Contains(pfx, e.Message);
    }

    [Fact]
    public void Apply_PemCertificateAndKey_IsPickedForItsHostOnly()
    {
        using var ca = Ca("Ghostman Test CA");
        using var leaf = Leaf(ca, "client", server: false);
        var key = Path.Combine(dir, "client.key");
        File.WriteAllText(key, leaf.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem());
        using var h = new SocketsHttpHandler();

        NetworkOptions.Apply(h, new RequestSettings
        {
            ClientCertificates = [new() { Host = "api.test", CrtPath = WritePem("client.crt", leaf), KeyPath = key }],
        });
        var select = h.SslOptions.LocalCertificateSelectionCallback!;

        var picked = Assert.IsType<X509Certificate2>(select(this, "api.test", [], null, []));
        Assert.True(picked.HasPrivateKey);
        Assert.Equal(leaf.Thumbprint, picked.Thumbprint);
        Assert.Null(select(this, "other.test", [], null, []));
    }

    // ---- custom CA ----

    [Fact]
    public void TrustedWith_ChainErrorFixedByACustomRoot_IsAccepted_OtherRootsAndNameErrorsAreNot()
    {
        using var ca = Ca("Ghostman Test CA");
        using var other = Ca("Someone Else");
        using var leaf = Leaf(ca, "localhost", server: true);

        Assert.True(NetworkOptions.TrustedWith([ca], leaf, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(NetworkOptions.TrustedWith([other], leaf, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(NetworkOptions.TrustedWith([ca], leaf, null,
            SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.True(NetworkOptions.TrustedWith([], leaf, null, SslPolicyErrors.None));
    }

    /// <summary>End to end: a server signed by a custom CA that requires a client certificate (mTLS).</summary>
    [Fact]
    public async Task Execute_CustomCaAndClientCertificate_ReachesAServerThatRequiresBoth()
    {
        using var ca = Ca("Ghostman Test CA");
        using var serverCert = Leaf(ca, "localhost", server: true);
        using var clientCert = Leaf(ca, "ghostman-client", server: false);
        var pfx = Path.Combine(dir, "client.pfx");
        File.WriteAllBytes(pfx, clientCert.Export(X509ContentType.Pkcs12, "pw"));

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, o => o.UseHttps(new HttpsConnectionAdapterOptions
        {
            ServerCertificate = serverCert,
            ClientCertificateMode = ClientCertificateMode.RequireCertificate,
            ClientCertificateValidation = (_, _, _) => true,
        })));
        await using var app = builder.Build();
        app.Run(async ctx => await ctx.Response.WriteAsync((await ctx.Connection.GetClientCertificateAsync())?.Subject ?? "none"));
        await app.StartAsync();
        var url = app.Urls.First().Replace("127.0.0.1", "localhost");

        using var ex = new RequestExecutor();
        var withoutCa = await ex.ExecuteAsync(new RequestDef { Url = url }, null, new RequestSettings());
        var r = await ex.ExecuteAsync(new RequestDef { Url = url }, null, new RequestSettings
        {
            CaCertificatePaths = [WritePem("ca.pem", ca)],
            ClientCertificates = [new() { Host = "localhost", PfxPath = pfx, Passphrase = "pw" }],
        });

        Assert.NotNull(withoutCa.Error);
        Assert.Null(r.Error);
        Assert.Equal("CN=ghostman-client", r.Body);
    }

    // ---- secrets ----

    [Fact]
    public void Store_ProxyPasswordAndPassphrases_AreEncryptedAtRestAndReadBack()
    {
        var path = Path.Combine(dir, "data.json");
        var data = new AppData();
        data.Settings.Proxy = new() { Mode = ProxyMode.Manual, Url = "http://p:1", User = "proxy-user", Password = "CANARY-proxy-pw" };
        data.Settings.ClientCertificates = [new() { Host = "h", PfxPath = "c.pfx", Passphrase = "CANARY-passphrase" }];

        new JsonAppDataStore(path, TestKeys.Fixed).Save(data);
        var raw = File.ReadAllText(path);
        var back = new JsonAppDataStore(path, TestKeys.Fixed).Load();

        Assert.DoesNotContain("CANARY", raw);
        Assert.Contains("proxy-user", raw);
        Assert.Equal("CANARY-proxy-pw", back.Settings.Proxy.Password);
        Assert.Equal("CANARY-passphrase", back.Settings.ClientCertificates[0].Passphrase);
        Assert.Equal(ProxyMode.Manual, back.Settings.Proxy.Mode);
    }

    [Fact]
    public void Store_OlderFileWithoutTheNewSettings_LoadsTheDefaults()
    {
        var path = Path.Combine(dir, "data.json");
        new JsonAppDataStore(path, TestKeys.Fixed).Save(new AppData());
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var settings = json["Settings"]!.AsObject();
        settings.Remove("Proxy");
        settings.Remove("ClientCertificates");
        settings.Remove("CaCertificatePaths");
        File.WriteAllText(path, json.ToJsonString());

        var back = new JsonAppDataStore(path, TestKeys.Fixed).Load();

        Assert.Equal("", NetworkOptions.Fingerprint(back.Settings));
    }

    // ---- code generation ----

    [Fact]
    public void Curl_AddsProxyCertificateAndCaOptions_WithoutSecrets()
    {
        var s = new RequestSettings
        {
            Proxy = { Mode = ProxyMode.Manual, Url = "http://127.0.0.1:8888", User = "u", Password = "secret-pw", Bypass = ["*.corp.test"] },
            ClientCertificates = [new() { Host = "api.test", CrtPath = "/c/client.crt", KeyPath = "/c/client.key", Passphrase = "secret-pass" }],
            CaCertificatePaths = ["/c/ca.pem"],
        };

        var curl = CodeGenerator.Generate("cURL", new RequestDef { Url = "https://api.test/x" }, null, s);

        Assert.Contains("--proxy 'http://127.0.0.1:8888'", curl);
        Assert.Contains("--proxy-user 'u'", curl);
        Assert.Contains("--noproxy '.corp.test'", curl);
        Assert.Contains("--cert '/c/client.crt'", curl);
        Assert.Contains("--key '/c/client.key'", curl);
        Assert.Contains("--cacert '/c/ca.pem'", curl);
        Assert.DoesNotContain("secret", curl);
    }

    [Fact]
    public void Generate_OtherLanguages_SayTheSettingsAreNotApplied_DefaultsAddNothing()
    {
        var req = new RequestDef { Url = "https://api.test/x" };
        var manual = new RequestSettings { Proxy = { Mode = ProxyMode.Manual, Url = "http://p:1" } };

        Assert.StartsWith("# Ghostman's proxy", CodeGenerator.Generate("PowerShell", req, null, manual));
        Assert.StartsWith("// Ghostman's proxy", CodeGenerator.Generate("C# HttpClient", req, null, manual));
        Assert.Equal(CodeGenerator.Generate("cURL", req, null), CodeGenerator.Generate("cURL", req, null, new RequestSettings()));
    }
}

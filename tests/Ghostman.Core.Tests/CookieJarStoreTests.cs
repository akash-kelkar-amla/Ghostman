using System.Net;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

/// <summary>The cookie jar kept between runs, encrypted beside the data (ADR 0077, #244).</summary>
public sealed class CookieJarStoreTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-cookies-{Guid.NewGuid():N}");
    string File_ => Path.Combine(dir, "cookies.json");

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (DirectoryNotFoundException) { }
    }

    static CookieContainer Jar(params Cookie[] cookies)
    {
        var jar = new CookieContainer();
        foreach (var c in cookies) jar.Add(c);
        return jar;
    }

    CookieContainer Reload(IDeviceKeyStore? keys = null)
    {
        var jar = new CookieContainer();
        new CookieJarStore(File_, keys ?? TestKeys.Fixed).Load(jar);
        return jar;
    }

    [Fact]
    public void SaveAndLoad_EveryFieldRoundTrips_AndCookiesGoWhereTheyWentBefore()
    {
        var expires = DateTime.UtcNow.AddDays(3);
        var jar = new CookieContainer();
        var site = new Uri("https://app.test/api/login");
        jar.SetCookies(site, $"sid=abc; Path=/api; Secure; HttpOnly; Expires={expires:R}");   // host-only
        jar.SetCookies(site, "theme=dark; Domain=app.test; Path=/");                           // a domain cookie, for the session

        new CookieJarStore(File_, TestKeys.Fixed).Save(jar);
        var back = Reload();

        var sid = back.GetAllCookies().Single(c => c.Name == "sid");
        Assert.Equal(("abc", "/api", true, true), (sid.Value, sid.Path, sid.Secure, sid.HttpOnly));
        Assert.Equal(expires, sid.Expires.ToUniversalTime(), TimeSpan.FromSeconds(1));
        Assert.Equal(DateTime.MinValue, back.GetAllCookies().Single(c => c.Name == "theme").Expires);   // a session cookie is kept too
        foreach (var url in new[] { "https://app.test/api/me", "https://www.app.test/api/me", "http://app.test/api/me", "https://app.test/" })
            Assert.Equal(jar.GetCookieHeader(new Uri(url)), back.GetCookieHeader(new Uri(url)));
        Assert.Equal("theme=dark", back.GetCookieHeader(new Uri("https://www.app.test/api/me")));   // host-only stays host-only
    }

    [Fact]
    public void Save_NeverWritesCookiesInClearText()
    {
        new CookieJarStore(File_, TestKeys.Fixed).Save(Jar(new Cookie("sid", "secret-session-value", "/", "app.test")));

        var text = File.ReadAllText(File_);
        Assert.StartsWith("v1:", text);
        Assert.DoesNotContain("secret-session-value", text);
        Assert.DoesNotContain("sid", text);
    }

    [Fact]
    public void Save_WithoutADeviceKey_WritesNothing()
    {
        new CookieJarStore(File_, DeviceKeys.None).Save(Jar(new Cookie("sid", "1", "/", "app.test")));

        Assert.False(File.Exists(File_));
    }

    [Fact]
    public void ExpiredCookies_AreDroppedOnSaveAndLoad()
    {
        var store = new CookieJarStore(File_, TestKeys.Fixed);
        store.Save(Jar(new Cookie("soon", "1", "/", "app.test") { Expires = DateTime.Now.AddSeconds(1) }, new Cookie("keep", "1", "/", "app.test")));
        Thread.Sleep(1200);

        var back = Reload();

        Assert.Equal(["keep"], back.GetAllCookies().Select(c => c.Name));
    }

    [Fact]
    public void Load_UnreadableFile_IsSetAsideAndTheJarStartsEmpty()
    {
        new CookieJarStore(File_, TestKeys.Fixed).Save(Jar(new Cookie("sid", "1", "/", "app.test")));

        var back = Reload(TestKeys.Other);   // a new device key cannot read it

        Assert.Empty(back.GetAllCookies());
        Assert.False(File.Exists(File_));
        Assert.True(File.Exists(Path.Combine(dir, "cookies.bad.json")));
    }

    [Fact]
    public void Load_CorruptFile_NeverThrows()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(File_, "not a cookie file");

        Assert.Empty(Reload().GetAllCookies());
    }

    [Fact]
    public void Save_KeepOffOrEmptyJar_DeletesTheFile()
    {
        new CookieJarStore(File_, TestKeys.Fixed).Save(Jar(new Cookie("sid", "1", "/", "app.test")));
        var store = new CookieJarStore(File_, TestKeys.Fixed);
        var jar = new CookieContainer();
        store.Load(jar);

        store.Save(jar, keep: false);
        Assert.False(File.Exists(File_));

        store.Save(jar);   // keep on again: written back
        Assert.True(File.Exists(File_));

        foreach (Cookie c in jar.GetAllCookies()) c.Expired = true;   // "Delete all"
        store.Save(jar);
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public void Save_UnchangedJar_DoesNotRewriteTheFile()
    {
        var store = new CookieJarStore(File_, TestKeys.Fixed);
        var jar = Jar(new Cookie("sid", "1", "/", "app.test"));
        store.Save(jar);
        var first = File.ReadAllText(File_);

        store.Save(jar);

        Assert.Equal(first, File.ReadAllText(File_));   // a fresh nonce would have changed it
    }
}

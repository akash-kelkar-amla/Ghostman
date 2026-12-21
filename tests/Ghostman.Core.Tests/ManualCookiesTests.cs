using System.Net;
using Ghostman.Core.Http;

namespace Ghostman.Tests;

/// <summary>Cookies added and edited by hand (#244, ADR 0077): a domain and a Set-Cookie line.</summary>
public sealed class ManualCookiesTests
{
    static readonly Uri Api = new("https://app.test/api/me");

    [Fact]
    public void Set_AddsTheCookie_WithEveryAttribute()
    {
        var jar = new CookieContainer();
        var expires = DateTime.UtcNow.AddDays(3);

        Assert.Null(ManualCookies.Set(jar, "app.test", $"sid=abc; Path=/api; Expires={expires:R}; Secure; HttpOnly"));

        var sid = Assert.Single(jar.GetAllCookies());
        Assert.Equal(("sid", "abc", "/api", true, true), (sid.Name, sid.Value, sid.Path, sid.Secure, sid.HttpOnly));
        Assert.Equal(expires.ToString("R"), sid.Expires.ToUniversalTime().ToString("R"));
        Assert.Equal("sid=abc", jar.GetCookieHeader(Api));
        Assert.Equal("", jar.GetCookieHeader(new Uri("https://app.test/other")));
    }

    [Theory]
    [InlineData("sid=abc; Path=/", "")]                        // no Domain attribute: host-only
    [InlineData("sid=abc; Path=/; Domain=app.test", "sid=abc")] // a domain cookie reaches subdomains
    public void Set_KeepsHostOnlyAndDomainCookiesApart(string line, string sentToSubdomain)
    {
        var jar = new CookieContainer();

        Assert.Null(ManualCookies.Set(jar, ".app.test", line));

        Assert.Equal("sid=abc", jar.GetCookieHeader(Api));
        Assert.Equal(sentToSubdomain, jar.GetCookieHeader(new Uri("https://www.app.test/")));
    }

    [Fact]
    public void Set_Replacing_RenamesTheCookie()
    {
        var jar = new CookieContainer();
        ManualCookies.Set(jar, "app.test", "old=1; Path=/");

        Assert.Null(ManualCookies.Set(jar, "app.test", "new=2; Path=/", jar.GetAllCookies().Single()));

        Assert.Equal("new=2", jar.GetCookieHeader(Api));
    }

    [Fact]
    public void Set_Replacing_ChangesTheValueInPlace()
    {
        var jar = new CookieContainer();
        ManualCookies.Set(jar, "app.test", "sid=1; Path=/");

        Assert.Null(ManualCookies.Set(jar, "app.test", "sid=2; Path=/", jar.GetAllCookies().Single()));

        Assert.Equal("sid=2", jar.GetCookieHeader(Api));
    }

    [Theory]
    [InlineData("", "sid=1")]                                  // no domain
    [InlineData("not a host", "sid=1")]
    [InlineData("app.test", "")]                               // no cookie
    [InlineData("app.test", "sid=1; Domain=other.test")]       // Domain does not match
    [InlineData("app.test", "sid=1; Expires=Thu, 01 Jan 2004 00:00:00 GMT")]   // already expired
    public void Set_RejectsWhatIsNotACookie_AndLeavesTheJarAsItWas(string domain, string line)
    {
        var jar = new CookieContainer();
        ManualCookies.Set(jar, "app.test", "keep=1; Path=/");

        Assert.NotNull(ManualCookies.Set(jar, domain, line, jar.GetAllCookies().Single()));

        Assert.Equal("keep=1", jar.GetCookieHeader(Api));
    }

    [Fact]
    public void Format_GivesALineThatPutsTheCookieBackAsItWas()
    {
        var jar = new CookieContainer();
        jar.SetCookies(new Uri("https://app.test/"), $"sid=abc; Path=/api; Expires={DateTime.UtcNow.AddDays(1):R}; Secure; HttpOnly");
        jar.SetCookies(new Uri("https://app.test/"), "theme=dark; Domain=app.test; Path=/");

        var back = new CookieContainer();
        foreach (Cookie c in jar.GetAllCookies()) Assert.Null(ManualCookies.Set(back, c.Domain, ManualCookies.Format(jar, c)));

        foreach (var url in new[] { "https://app.test/api/me", "https://www.app.test/api/me", "https://app.test/" })
            Assert.Equal(jar.GetCookieHeader(new Uri(url)), back.GetCookieHeader(new Uri(url)));
        Assert.Equal(jar.GetAllCookies().Select(c => (c.Name, c.Secure, c.HttpOnly, c.Expires.ToString("R"))).OrderBy(x => x.Name),
            back.GetAllCookies().Select(c => (c.Name, c.Secure, c.HttpOnly, c.Expires.ToString("R"))).OrderBy(x => x.Name));
    }
}

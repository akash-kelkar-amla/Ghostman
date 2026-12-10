using Ghostman.Core.Security;

namespace Ghostman.Core.Tests;

/// <summary>The URL check before anything is handed to the OS shell or loaded in the preview (issue #235).</summary>
public class WebLinksTests
{
    [Theory]
    [InlineData("https://example.com/docs")]
    [InlineData("http://localhost:5000/signin?x=1")]
    [InlineData("HTTPS://EXAMPLE.COM/")]
    public void Web_accepts_http_and_https(string url) => Assert.NotNull(WebLinks.Web(url));

    [Theory]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("file://attacker/share/a.png")]
    [InlineData(@"\\attacker\share\a.png")]
    [InlineData("//attacker/share")]
    [InlineData(@"C:\Windows\System32\calc.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ms-settings:privacy")]
    [InlineData("search-ms:query=x")]
    [InlineData("ftp://example.com/a")]
    [InlineData("data:text/html,<script>1</script>")]
    [InlineData("/relative/path")]
    [InlineData("not a url")]
    [InlineData("")]
    [InlineData(null)]
    public void Web_refuses_every_other_scheme(string? url) => Assert.Null(WebLinks.Web(url));

    [Theory]
    [InlineData("https://github.com/akash-kelkar-amla/Ghostman/releases/tag/v1.2.0", true)]
    [InlineData("https://GitHub.com/x", true)]
    [InlineData("http://github.com/x", false)]            // https only
    [InlineData("https://github.com.evil.com/x", false)]
    [InlineData("https://evil.com/github.com", false)]
    [InlineData("https://gist.github.com/x", false)]
    [InlineData("file://github.com/share/setup.exe", false)]
    [InlineData(@"\\github.com\share\setup.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ghostman-update:run", false)]
    public void UpdatePage_accepts_only_https_github_com(string url, bool accepted) =>
        Assert.Equal(accepted, WebLinks.UpdatePage(url) != null);
}

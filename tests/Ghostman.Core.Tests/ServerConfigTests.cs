using Ghostman.Server;

namespace Ghostman.Tests;

/// <summary>Issue #232: the shipped settings trust no issuer, only Development trusts the dev tenant, and backups are owner-only.</summary>
public class ServerConfigTests
{
    const string DevTenant = "https://dev-odfsvxv3n6n4zi14.us.auth0.com/";

    static string ServerDir()
    {
        for (var dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            var server = Path.Combine(dir, "src", "Ghostman.Server");
            if (File.Exists(Path.Combine(server, "appsettings.json"))) return server;
        }
        throw new DirectoryNotFoundException("src/Ghostman.Server not found above the test output.");
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void ReadIssuers_ShippedSettingsOutsideDevelopment_TrustNoIssuer(string environment)
    {
        var issuers = ServerApp.ReadIssuers(ServerApp.LoadConfig(environment, ServerDir()));

        Assert.DoesNotContain(issuers, i => i.Issuer == DevTenant);
        Assert.Empty(issuers);
    }

    [Fact]
    public void ReadIssuers_Development_TrustsDevTenantWithItsClaims()
    {
        var issuer = Assert.Single(ServerApp.ReadIssuers(ServerApp.LoadConfig("Development", ServerDir())));

        Assert.Equal(DevTenant, issuer.Issuer);
        Assert.Equal("https://api.ghostman.dev", issuer.Audience);
        Assert.Equal("https://ghostman.dev/email", issuer.EmailClaim);
        Assert.Equal("https://ghostman.dev/email_verified", issuer.EmailVerifiedClaim);
    }

    [Fact]
    public void DevelopmentSettings_AreNotPublished()
    {
        var csproj = File.ReadAllText(Path.Combine(ServerDir(), "Ghostman.Server.csproj"));

        Assert.Contains("<Content Update=\"appsettings.Development.json\" CopyToPublishDirectory=\"Never\" />", csproj);
    }

    [Fact]
    public async Task Backup_ExistingFile_IsOverwrittenAndOwnerOnlyOnUnix()
    {
        var dir = Directory.CreateTempSubdirectory("ghostman-backup-").FullName;
        var file = Path.Combine(dir, "backup.json");
        await File.WriteAllTextAsync(file, new string('x', 10_000)); // longer than the backup: must be truncated
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, (UnixFileMode)0b110_100_100); // 0644
        try
        {
            await new SharedStore().Backup(file);

            var backup = System.Text.Json.JsonSerializer.Deserialize<StoreBackupData>(await File.ReadAllTextAsync(file));
            Assert.NotNull(backup);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
        finally { Directory.Delete(dir, true); }
    }
}

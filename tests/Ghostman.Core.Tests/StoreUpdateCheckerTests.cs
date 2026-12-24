using Ghostman.Core.Updates;

namespace Ghostman.Core.Tests;

public class StoreUpdateCheckerTests
{
    [Fact]
    public async Task CheckAsync_NeverOffersAnUpdate()
    {
        IUpdateChecker checker = new StoreUpdateChecker();

        var result = await checker.CheckAsync();

        Assert.True(checker.UpdatedByStore);
        Assert.False(result.IsUpdateAvailable);
        Assert.Null(result.Error);
    }

    [Fact]
    public void UpdateChecker_IsNotUpdatedByStore()
    {
        IUpdateChecker checker = new UpdateChecker();

        Assert.False(checker.UpdatedByStore);
    }

    [Fact]
    public void IsStorePackage_NeedsThePackageManifestNextToTheApp()
    {
        var dir = Directory.CreateTempSubdirectory("ghostman-store-").FullName;
        try
        {
            Assert.False(StoreUpdateChecker.IsStorePackage(dir));

            File.WriteAllText(Path.Combine(dir, "AppxManifest.xml"), "<Package/>");

            Assert.True(StoreUpdateChecker.IsStorePackage(dir));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

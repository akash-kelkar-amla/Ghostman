using System.Net;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>The cookie jar kept between runs (ADR 0077, #244): loaded at start, saved with the data, cleared by Settings.</summary>
public sealed class PersistentCookiesTests : IDisposable
{
    readonly string file = Path.Combine(Path.GetTempPath(), $"ghostman-cookies-{Guid.NewGuid():N}", "cookies.json");

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (DirectoryNotFoundException) { }
    }

    class MemoryStore(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    (MainViewModel Vm, RequestExecutor Executor) Start(AppData? data = null)
    {
        var executor = new RequestExecutor(new HttpClient());
        return (new MainViewModel(new MemoryStore(data ?? new AppData()), executor, cookieJar: new CookieJarStore(file, TestKeys.Fixed)), executor);
    }

    static void SetCookie(RequestExecutor executor) => executor.Cookies.SetCookies(new Uri("https://app.test/"), "sid=abc; Path=/");

    [Fact]
    public void Restart_KeepsTheJar_AndTheCookiesTabShowsIt()
    {
        var (first, executor) = Start();
        SetCookie(executor);
        Assert.Null(first.Persist());

        var (second, _) = Start();

        Assert.Equal(["sid"], second.Cookies.Items.Select(c => c.Name));
        Assert.Contains("Kept between runs.", second.Cookies.Lifetime);
    }

    [Fact]
    public void SettingOff_ClearsTheFile_AndTheNextRunStartsEmpty()
    {
        var data = new AppData();
        var (vm, executor) = Start(data);
        SetCookie(executor);
        vm.Persist();
        Assert.True(File.Exists(file));

        data.Settings.PersistCookies = false;
        vm.Persist();

        Assert.False(File.Exists(file));
        Assert.Contains("Cleared when Ghostman closes.", vm.Cookies.Lifetime);
        Assert.Empty(Start(data).Vm.Cookies.Items);
    }

    [Fact]
    public void DeleteAll_IsSavedToo()
    {
        var (vm, executor) = Start();
        SetCookie(executor);
        vm.Persist();

        vm.Cookies.ClearCommand.Execute(null);
        vm.Persist();

        Assert.False(File.Exists(file));
    }

    [Fact]
    public void AddedByHand_ThenEdited_SurvivesARestart()
    {
        var (vm, _) = Start();
        vm.Cookies.AddCommand.Execute(null);
        (vm.Cookies.EditDomain, vm.Cookies.EditText) = ("app.test", "sid=1; Path=/");
        vm.Cookies.SaveEditCommand.Execute(null);
        vm.Cookies.EditCommand.Execute(vm.Cookies.Items.Single());
        Assert.Equal("app.test", vm.Cookies.EditDomain);
        vm.Cookies.EditText = vm.Cookies.EditText.Replace("sid=1", "token=2");
        vm.Cookies.SaveEditCommand.Execute(null);
        Assert.False(vm.Cookies.IsEditing);
        vm.Persist();

        var (second, _) = Start();

        Assert.Equal([("token", "2")], second.Cookies.Items.Select(c => (c.Name, c.Value)));
    }

    [Fact]
    public void ABadCookieLine_KeepsTheEditorOpen_WithTheReason()
    {
        var (vm, _) = Start();
        vm.Cookies.AddCommand.Execute(null);
        (vm.Cookies.EditDomain, vm.Cookies.EditText) = ("app.test", "sid=1; Domain=other.test");

        vm.Cookies.SaveEditCommand.Execute(null);

        Assert.True(vm.Cookies.IsEditing);
        Assert.NotNull(vm.Cookies.EditError);
        Assert.Empty(vm.Cookies.Items);
    }

    [Fact]
    public void WithoutAStore_TheJarIsMemoryOnly_AsBefore()
    {
        var vm = new MainViewModel(new MemoryStore(new AppData()), new RequestExecutor(new HttpClient()));

        Assert.Contains("Cleared when Ghostman closes.", vm.Cookies.Lifetime);
    }
}

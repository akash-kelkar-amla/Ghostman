using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>The Proxy and Certificates categories of Settings (ADR 0076).</summary>
public class NetworkSettingsViewModelTests
{
    [Fact]
    public void ProxyMode_Manual_EnablesTheManualFieldsAndIsSaved()
    {
        var s = new RequestSettings();
        var vm = new NetworkSettingsViewModel(s);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.ProxyMode = ProxyMode.Manual;

        Assert.Equal(ProxyMode.Manual, s.Proxy.Mode);
        Assert.True(vm.IsManualProxy);
        Assert.Contains(nameof(vm.IsManualProxy), changed);
    }

    [Fact]
    public void BypassAndCaText_OneEntryPerLine_BlanksAndRepeatsDropped()
    {
        var s = new RequestSettings();
        var vm = new NetworkSettingsViewModel(s);

        vm.ProxyBypassText = "localhost\r\n\r\n *.corp.test \nLOCALHOST";
        vm.CaPathsText = "/a/ca.pem\n";

        Assert.Equal(["localhost", "*.corp.test"], s.Proxy.Bypass);
        Assert.Equal(["/a/ca.pem"], s.CaCertificatePaths);
    }

    [Fact]
    public void Certificates_AddEditRemove_ReplaceTheSettingsListInsteadOfChangingIt()
    {
        var s = new RequestSettings();
        var vm = new NetworkSettingsViewModel(s);

        vm.AddCertificateCommand.Execute(null);
        var afterAdd = s.ClientCertificates;
        var row = Assert.Single(vm.Certificates);
        row.Host = " api.test ";
        var edited = s.ClientCertificates;
        vm.RemoveCertificateCommand.Execute(row);

        Assert.Single(afterAdd);
        Assert.Equal("", afterAdd[0].Host);   // a request in flight never sees a half-made edit
        Assert.Equal("api.test", Assert.Single(edited).Host);
        Assert.Empty(s.ClientCertificates);
    }

    [Fact]
    public async Task Browse_SetsThePathFromThePicker_CancelLeavesItAlone()
    {
        var s = new RequestSettings { ClientCertificates = [new() { Host = "h", PfxPath = "old.pfx" }] };
        string? answer = null;
        var vm = new NetworkSettingsViewModel(s) { AskCertificateFile = _ => Task.FromResult(answer) };
        var row = vm.Certificates[0];

        await row.BrowsePfxCommand.ExecuteAsync(null);
        Assert.Equal("old.pfx", s.ClientCertificates[0].PfxPath);

        answer = "/certs/new.pfx";
        await row.BrowsePfxCommand.ExecuteAsync(null);
        Assert.Equal("/certs/new.pfx", s.ClientCertificates[0].PfxPath);

        await vm.AddCaFileCommand.ExecuteAsync(null);
        Assert.Equal(["/certs/new.pfx"], s.CaCertificatePaths);
    }
}

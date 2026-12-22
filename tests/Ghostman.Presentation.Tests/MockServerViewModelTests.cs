using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Presentation.Tests;

public class MockServerViewModelTests
{
    static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public void Start_stop_copy_url_and_busy_port_work()
    {
        var col = new Collection { Name = "API" };
        var req = new RequestDef { Name = "Ping", Method = "GET", Url = "/ping" };
        req.SavedResponses.Add(new SavedResponse { Name = "OK", Status = 200, Body = "ok" });
        col.Requests.Add(req);

        var port = FreePort();
        string? copied = null;
        string? savedVarUrl = null;

        using var vm = new MockServerViewModel(col)
        {
            Port = port,
            CopyToClipboard = text => copied = text,
            SetMockUrlVariable = url => { savedVarUrl = url; return $"Saved {url}"; },
        };

        Assert.False(vm.IsRunning);
        Assert.Single(vm.Routes);

        vm.Start();
        Assert.True(vm.IsRunning);
        Assert.False(vm.HasError);
        Assert.Equal(port, col.Mock!.Port);

        vm.CopyUrlCommand.Execute(null);
        Assert.Equal($"http://127.0.0.1:{port}", copied);

        vm.CreateMockUrlVariableCommand.Execute(null);
        Assert.Equal($"http://127.0.0.1:{port}", savedVarUrl);

        // Busy port fails cleanly without crashing
        using var other = new MockServerViewModel(col) { Port = port };
        other.Start();
        Assert.False(other.IsRunning);
        Assert.True(other.HasError);

        vm.Stop();
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public void CollectionsViewModel_raises_MockServerRequested()
    {
        var col = new Collection { Name = "Billing" };
        var vm = new CollectionsViewModel(new ObservableCollection<Collection>([col]));
        Collection? requested = null;
        vm.MockServerRequested += c => requested = c;

        vm.Selected = col;
        vm.OpenMockServerCommand.Execute(null);

        Assert.Same(col, requested);
    }
}

using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;

namespace Ghostman.Desktop.Tests;

public class MockServerViewTests
{
    [AvaloniaFact]
    public void Collection_context_menu_has_mock_item_and_opens_tab()
    {
        var window = TestShell.NewWindow(out var vm);
        var col = new Collection { Name = "Orders" };
        var req = new RequestDef { Name = "List Orders", Method = "GET", Url = "/orders" };
        req.SavedResponses.Add(new SavedResponse { Name = "OK", Status = 200, Body = "[]" });
        col.Requests.Add(req);
        vm.Collections.Items.Add(col);

        window.Show();

        var colMenu = window.Sidebar.NodeContextMenu(col);
        Assert.Contains(colMenu.Items.OfType<MenuItem>(), m => (string?)m.Header == "Mock collection");

        vm.Collections.Selected = col;
        vm.Collections.OpenMockServerCommand.Execute(null);

        Assert.True(vm.Tabs.Selected.IsMockServer);
        var mockView = window.FindControl<MockServerView>("MockServerTabView")!;
        Assert.True(mockView.IsVisible);
        Assert.NotNull(mockView.FindControl<Button>("MockStartButton"));
        Assert.NotNull(mockView.FindControl<ListBox>("MockRoutesList"));

        window.Close();
    }
}

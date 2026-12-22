using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Ghostman.Desktop.Views;

namespace Ghostman.Desktop.Tests;

/// <summary>The gRPC tab (ADR 0080): opened from the sidebar's New menu, it replaces the HTTP editor.</summary>
public class GrpcViewTests
{
    [AvaloniaFact]
    public void New_gRPC_request_shows_the_gRPC_panel_instead_of_the_HTTP_editor()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        var workspace = window.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "WorkspaceGrid");
        var grpcView = window.FindControl<GrpcView>("GrpcTabView")!;
        Assert.True(workspace.IsEffectivelyVisible);

        vm.Tabs.NewGrpcCommand.Execute(null);

        Assert.True(vm.Tabs.Selected.IsGrpc);
        Assert.False(workspace.IsEffectivelyVisible);
        Assert.True(grpcView.IsEffectivelyVisible);
        Assert.Same(vm.Tabs.Selected.Grpc, grpcView.DataContext);
        Assert.NotNull(grpcView.FindControl<Button>("GrpcInvokeButton"));
        grpcView.FindControl<TabControl>("GrpcRequestTabs")!.SelectedIndex = 2;   // Authorization
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Same(vm.Tabs.Selected.Editor.Request.Auth, grpcView.FindControl<AuthEditor>("GrpcAuthEditor")!.DataContext);
        Assert.Equal("gRPC", vm.Tabs.Selected.Badge);

        vm.Tabs.NewCommand.Execute(null);   // back to an HTTP tab
        Assert.True(workspace.IsEffectivelyVisible);
        Assert.False(grpcView.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void New_menu_Request_submenu_offers_HTTP_gRPC_and_GraphQL()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        var button = window.FindControl<Button>("SidebarNewButton")!;
        var flyout = (MenuFlyout)button.Flyout!;
        flyout.ShowAt(button);
        var request = flyout.Items.OfType<MenuItem>().First();
        request.IsSubMenuOpen = true;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal("Request", request.Header);
        var kinds = request.Items.OfType<MenuItem>().ToArray();
        Assert.Equal(["HTTP", "gRPC", "GraphQL"], kinds.Select(i => (string)i.Header!));
        Assert.Same(vm.Tabs.NewCommand, kinds[0].Command);
        Assert.Same(vm.Tabs.NewGrpcCommand, kinds[1].Command);
        Assert.Same(vm.Tabs.NewGraphQLCommand, kinds[2].Command);
        window.Close();
    }
}

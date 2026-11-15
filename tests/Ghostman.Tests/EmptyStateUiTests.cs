using System.Net;
using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;
using Ghostman.ViewModels;
using Ghostman.Views;

namespace Ghostman.Tests;

public class EmptyStateUiTests
{
    [Fact]
    public void Clean_workspace_shows_empty_states_for_collections_history_and_cookies() => UiHarness.InWindow((window, vm) =>
    {
        var collectionsEmpty = (FrameworkElement)window.FindName("CollectionsEmptyState");
        var historyEmpty = (FrameworkElement)window.FindName("HistoryEmptyState");
        var cookiesEmpty = (FrameworkElement)window.FindName("CookiesEmptyState");

        Assert.NotNull(collectionsEmpty);
        Assert.NotNull(historyEmpty);
        Assert.NotNull(cookiesEmpty);

        Assert.Equal(Visibility.Visible, collectionsEmpty.Visibility);
        Assert.Equal(Visibility.Visible, historyEmpty.Visibility);
        Assert.Equal(Visibility.Visible, cookiesEmpty.Visibility);

        var createBtn = (Button)window.FindName("EmptyCreateCollectionButton");
        var importBtn = (Button)window.FindName("EmptyImportCollectionButton");
        Assert.NotNull(createBtn);
        Assert.NotNull(importBtn);
        Assert.Same(vm.Collections.NewCollectionCommand, createBtn.Command);
        Assert.Same(vm.Collections.ImportCommand, importBtn.Command);
    });

    [Fact]
    public void Adding_collection_toggles_collections_empty_state_to_collapsed() => UiHarness.InWindow((window, vm) =>
    {
        var collectionsEmpty = (FrameworkElement)window.FindName("CollectionsEmptyState");
        Assert.Equal(Visibility.Visible, collectionsEmpty.Visibility);

        vm.Collections.Items.Add(new Collection { Name = "My Collection" });
        UiHarness.Pump(window);

        Assert.Equal(Visibility.Collapsed, collectionsEmpty.Visibility);
    });

    [Fact]
    public void Filter_with_zero_matches_shows_no_matching_requests_and_clearing_restores_it() => UiHarness.InWindow((window, vm) =>
    {
        var coll = new Collection { Name = "API" };
        coll.Requests.Add(new RequestDef { Name = "Get Users", Url = "https://example.com/users" });
        vm.Collections.Items.Add(coll);
        UiHarness.Pump(window);

        var collectionsEmpty = (FrameworkElement)window.FindName("CollectionsEmptyState");
        var filterEmpty = (FrameworkElement)window.FindName("CollectionsFilterEmptyState");
        var clearFilterBtn = (Button)window.FindName("EmptyClearFilterButton");

        Assert.Equal(Visibility.Collapsed, collectionsEmpty.Visibility);
        Assert.Equal(Visibility.Collapsed, filterEmpty.Visibility);

        // Filter for non-matching query
        vm.Collections.Filter = "NonExistentQuery";
        UiHarness.Pump(window);

        Assert.Equal(Visibility.Collapsed, collectionsEmpty.Visibility);
        Assert.Equal(Visibility.Visible, filterEmpty.Visibility);
        Assert.Same(vm.Collections.ClearFilterCommand, clearFilterBtn.Command);

        // Clear filter
        clearFilterBtn.Command.Execute(null);
        UiHarness.Pump(window);

        Assert.Equal(Visibility.Collapsed, filterEmpty.Visibility);
        Assert.Equal("", vm.Collections.Filter);
    });

    [Fact]
    public void Adding_history_and_cookies_dismisses_their_empty_states() => UiHarness.InWindow((window, vm) =>
    {
        var historyEmpty = (FrameworkElement)window.FindName("HistoryEmptyState");
        var cookiesEmpty = (FrameworkElement)window.FindName("CookiesEmptyState");

        Assert.Equal(Visibility.Visible, historyEmpty.Visibility);
        Assert.Equal(Visibility.Visible, cookiesEmpty.Visibility);

        vm.History.Add(new RequestDef { Name = "Ping", Url = "https://example.com/ping" });
        vm.Cookies.Items.Add(new CookieRow(new Cookie("session", "abc", "/", "example.com")));
        UiHarness.Pump(window);

        Assert.Equal(Visibility.Collapsed, historyEmpty.Visibility);
        Assert.Equal(Visibility.Collapsed, cookiesEmpty.Visibility);
    });

    [Fact]
    public void Environment_dialog_empty_states_and_variable_grid_watermark() => UiHarness.OnSta(() =>
    {
        var vm = new EnvironmentsViewModel(new(), null);
        var dialog = new EnvironmentDialog(vm)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000,
            ShowInTaskbar = false
        };
        dialog.Show();
        try
        {
            UiHarness.Pump(dialog);

            var listHint = (FrameworkElement)dialog.FindName("EnvironmentListEmptyHint");
            var envEmpty = (FrameworkElement)dialog.FindName("EnvironmentEmptyState");
            var varGrid = (FrameworkElement)dialog.FindName("VarGrid");

            // No environments created & none selected
            Assert.Equal(Visibility.Visible, listHint.Visibility);
            Assert.Equal(Visibility.Visible, envEmpty.Visibility);
            Assert.Equal(Visibility.Collapsed, varGrid.Visibility);

            // Add an empty environment and select it
            var env = new EnvironmentSet { Name = "Staging" };
            vm.Items.Add(env);
            vm.Editing = env;
            UiHarness.Pump(dialog);

            Assert.Equal(Visibility.Collapsed, listHint.Visibility);
            Assert.Equal(Visibility.Collapsed, envEmpty.Visibility);
            Assert.Equal(Visibility.Visible, varGrid.Visibility);

            var varEmptyHint = (FrameworkElement)((VariablesGrid)varGrid).FindName("VariablesEmptyHint");
            Assert.NotNull(varEmptyHint);
            Assert.Equal(Visibility.Visible, varEmptyHint.Visibility);

            // Add a variable to the environment
            env.Vars.Add(new Variable { Key = "baseUrl", Value = "https://staging.example.com" });
            UiHarness.Pump(dialog);

            Assert.Equal(Visibility.Collapsed, varEmptyHint.Visibility);
        }
        finally
        {
            dialog.Close();
        }
    });
}

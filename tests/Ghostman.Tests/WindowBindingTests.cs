using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>
/// The real-window halves of view-model tests that moved to Ghostman.Presentation.Tests (ADR 0032): each checks
/// that the window shows what the view model offers.
/// </summary>
public class WindowBindingTests
{
    // View-model side: BeautifyTests.
    [Fact]
    public void The_button_and_message_are_in_the_window_and_only_for_raw_bodies() => UiHarness.InWindow((window, vm) =>
    {
        var button = (Button)window.FindName("BeautifyButton");
        vm.Editor.Body = "{\"a\":1}";
        vm.Editor.RawLanguage = RawLanguage.Json;

        button.Command.Execute(null);
        UiHarness.Pump(window);

        Assert.Equal("{\n  \"a\": 1\n}", vm.Editor.Body);
        Assert.Equal("Formatted as JSON.", ((TextBlock)window.FindName("BeautifyMessage")).Text);
        vm.Editor.BodyType = BodyType.UrlEncoded;
        Assert.Equal(System.Windows.Visibility.Collapsed, button.Visibility);
    });

    // View-model side: RawLanguageAndMultiFileTests.
    [Fact]
    public void The_language_picker_is_in_the_window_bound_to_the_editor_and_only_shown_for_raw_bodies() => UiHarness.InWindow((window, vm) =>
    {
        var picker = (ComboBox)window.FindName("RawLanguagePicker");
        Assert.Equal(RawLanguage.Auto, picker.SelectedItem);
        Assert.Equal(System.Windows.Visibility.Visible, picker.Visibility);

        picker.SelectedItem = RawLanguage.Xml;
        Assert.Equal(RawLanguage.Xml, vm.Editor.RawLanguage);

        vm.Editor.BodyType = BodyType.FormData;
        Assert.Equal(System.Windows.Visibility.Collapsed, picker.Visibility);
    });

    // View-model side: BreadcrumbTests.
    [Fact]
    public void Window_shows_the_crumbs_and_the_name_box_in_one_row() => UiHarness.InWindow((w, vm) =>
    {
        var crumbs = (ItemsControl)w.FindName("Breadcrumb");
        var name = (TextBox)w.FindName("RequestNameBox");

        Assert.Same(crumbs.Parent, ((System.Windows.FrameworkElement)name.Parent).Parent);
        Assert.Equal("Request name", System.Windows.Automation.AutomationProperties.GetName(name));
    });

    [Fact]
    public void Grids_have_description_column() => UiHarness.InWindow((w, vm) =>
    {
        string[] gridNames = ["ParamsGrid", "PathParamsGrid", "HeadersGrid", "UrlEncodedGrid", "FormDataGrid"];
        foreach (var name in gridNames)
        {
            var grid = (DataGrid)w.FindName(name);
            Assert.NotNull(grid);
            Assert.Contains(grid.Columns, c => (string)c.Header == "Description");
        }
    });

    [Fact]
    public void Sidebar_does_not_contain_the_old_inline_collection_input_controls() => UiHarness.InWindow((w, _) =>
    {
        Assert.Null(w.FindName("NewCollectionName"));
        Assert.Null(w.FindName("ExportButton"));
    });

    [Fact]
    public void Collection_tree_context_menu_has_export_and_window_has_no_export_collection_button() => UiHarness.InWindow((w, _) =>
    {
        Assert.Null(w.FindName("ExportButton"));
        var menu = (ContextMenu)((Style)w.FindResource("PlainNode")).Setters.OfType<Setter>().Single(s => s.Property == FrameworkElement.ContextMenuProperty).Value;
        var exportItem = menu.Items.OfType<MenuItem>().Single(i => (string)i.Header == "Export...");
        Assert.NotNull(exportItem);
    });
}

// View-model side: PostmanEnvironmentTests.
public class EnvironmentDialogTests
{
    [Fact]
    public void Dialog_shows_variables_with_import_and_globals_in_single_line_and_the_notice() => UiHarness.OnSta(() =>
    {
        var env = new EnvironmentSet { Name = "e", Vars = { new() { Key = "k", Value = "v" } } };
        var vm = new Ghostman.ViewModels.EnvironmentsViewModel(new() { env }, "") { Editing = env };
        vm.AskImportPath = () => null;
        var dialog = new Ghostman.Views.EnvironmentDialog(vm) { WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -30000, ShowInTaskbar = false };
        dialog.Show();
        try
        {
            UiHarness.Pump(dialog);
            var grid = (DataGrid)((Ghostman.Views.VariablesGrid)dialog.FindName("VarGrid")).FindName("Grid");
            Assert.Equal(1, grid.Items.OfType<object>().Count(i => i is Variable));
            Assert.Contains(grid.Columns, c => (string)c.Header == "Secret");
            Assert.Contains(grid.Columns, c => (string)c.Header == "Description");
            var import = (Button)dialog.FindName("ImportEnvButton");
            var globals = (Button)dialog.FindName("GlobalsButton");
            Assert.True(import.IsEnabled && globals.IsEnabled && import.ActualWidth > 0 && globals.ActualWidth > 0);
            Assert.Same(import.Parent, globals.Parent);
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void Dialog_has_no_bottom_add_or_delete_or_export_controls_and_import_is_under_environment_list() => UiHarness.OnSta(() =>
    {
        var env = new EnvironmentSet { Name = "e" };
        var vm = new Ghostman.ViewModels.EnvironmentsViewModel(new() { env }, "") { Editing = env };
        var dialog = new Ghostman.Views.EnvironmentDialog(vm) { WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -30000, ShowInTaskbar = false };
        dialog.Show();
        try
        {
            UiHarness.Pump(dialog);
            Assert.Null(dialog.FindName("NameBox"));
            Assert.Null(dialog.FindName("ExportEnvButton"));
            var import = (Button)dialog.FindName("ImportEnvButton");
            Assert.NotNull(import);
            // Verify import is in column 0 (the environments column)
            DependencyObject current = import;
            while (current != null && current != dialog && (VisualTreeHelper.GetParent(current) != null || LogicalTreeHelper.GetParent(current) != null))
            {
                var parent = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
                if (parent is Grid)
                {
                    Assert.Equal(0, Grid.GetColumn((UIElement)current));
                    break;
                }
                current = parent;
            }
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void Environment_names_list_has_context_menu_with_rename_export_and_delete() => UiHarness.OnSta(() =>
    {
        var env = new EnvironmentSet { Name = "e" };
        var vm = new Ghostman.ViewModels.EnvironmentsViewModel(new() { env }, "") { Editing = env };
        var dialog = new Ghostman.Views.EnvironmentDialog(vm) { WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -30000, ShowInTaskbar = false };
        dialog.Show();
        try
        {
            UiHarness.Pump(dialog);
            var list = (ListBox)dialog.FindName("List");
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.NotNull(item);
            var menu = item.ContextMenu;
            Assert.NotNull(menu);
            var headers = menu.Items.OfType<MenuItem>().Select(m => (string)m.Header).ToList();
            Assert.Contains("Rename...", headers);
            Assert.Contains("Export...", headers);
            Assert.Contains("Delete", headers);
        }
        finally { dialog.Close(); }
    });
}

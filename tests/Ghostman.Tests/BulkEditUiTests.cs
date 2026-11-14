using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

public class BulkEditUiTests
{
    [Fact]
    public void Bulk_edit_controls_exist_in_params_and_headers_tabs() => UiHarness.InWindow((w, vm) =>
    {
        var paramsButton = (Button)w.FindName("ParamsBulkEditButton");
        var paramsGrid = (DataGrid)w.FindName("ParamsGrid");
        var paramsBox = (TextBox)w.FindName("ParamsBulkTextBox");

        var headersButton = (Button)w.FindName("HeadersBulkEditButton");
        var headersGrid = (DataGrid)w.FindName("HeadersGrid");
        var headersBox = (TextBox)w.FindName("HeadersBulkTextBox");

        Assert.NotNull(paramsButton);
        Assert.NotNull(paramsGrid);
        Assert.NotNull(paramsBox);
        Assert.NotNull(headersButton);
        Assert.NotNull(headersGrid);
        Assert.NotNull(headersBox);

        // Initially in Key-Value Edit mode
        Assert.Equal("Bulk Edit", paramsButton.Content);
        Assert.Equal(Visibility.Visible, paramsGrid.Visibility);
        Assert.Equal(Visibility.Collapsed, paramsBox.Visibility);

        Assert.Equal("Bulk Edit", headersButton.Content);
        Assert.Equal(Visibility.Visible, headersGrid.Visibility);
        Assert.Equal(Visibility.Collapsed, headersBox.Visibility);
    });

    [Fact]
    public void Toggling_params_bulk_edit_button_switches_view_and_syncs_text() => UiHarness.InWindow((w, vm) =>
    {
        var paramsButton = (Button)w.FindName("ParamsBulkEditButton");
        var paramsBox = (TextBox)w.FindName("ParamsBulkTextBox");

        vm.Editor.Params.Add(new KeyValue { Key = "q", Value = "search" });
        vm.Editor.Params.Add(new KeyValue { Key = "debug", Value = "true", Enabled = false });

        // Toggle to Bulk Edit
        paramsButton.Command.Execute(null);
        UiHarness.Pump(w);

        Assert.True(vm.Editor.IsParamsBulkEdit);
        Assert.Equal("Key-Value Edit", paramsButton.Content);
        Assert.Equal(Visibility.Visible, paramsBox.Visibility);
        Assert.Equal("q:search\n//debug:true", paramsBox.Text);

        // Edit text in box
        paramsBox.Text = "tag:csharp\n//env:prod";
        UiHarness.Pump(w);

        Assert.Equal(2, vm.Editor.Params.Count);
        Assert.Equal("tag", vm.Editor.Params[0].Key);
        Assert.Equal("csharp", vm.Editor.Params[0].Value);
        Assert.True(vm.Editor.Params[0].Enabled);

        Assert.Equal("env", vm.Editor.Params[1].Key);
        Assert.Equal("prod", vm.Editor.Params[1].Value);
        Assert.False(vm.Editor.Params[1].Enabled);

        // Toggle back to Key-Value Edit
        paramsButton.Command.Execute(null);
        UiHarness.Pump(w);

        Assert.False(vm.Editor.IsParamsBulkEdit);
        Assert.Equal("Bulk Edit", paramsButton.Content);
        Assert.Equal(Visibility.Collapsed, paramsBox.Visibility);
        Assert.Equal(2, vm.Editor.Params.Count);
    });

    [Fact]
    public void Toggling_headers_bulk_edit_button_switches_view_and_syncs_text() => UiHarness.InWindow((w, vm) =>
    {
        var headersButton = (Button)w.FindName("HeadersBulkEditButton");
        var headersBox = (TextBox)w.FindName("HeadersBulkTextBox");
        var headersGrid = (DataGrid)w.FindName("HeadersGrid");

        vm.Editor.Headers.Add(new KeyValue { Key = "Accept", Value = "application/json" });

        // Toggle to Bulk Edit
        headersButton.Command.Execute(null);
        UiHarness.Pump(w);

        Assert.True(vm.Editor.IsHeadersBulkEdit);
        Assert.Equal("Key-Value Edit", headersButton.Content);
        Assert.Equal(Visibility.Visible, headersBox.Visibility);
        Assert.Equal(Visibility.Collapsed, headersGrid.Visibility);
        Assert.Equal("Accept:application/json", headersBox.Text);

        // Update bulk text
        headersBox.Text = "X-Custom: 42\n//X-Disabled: off";
        UiHarness.Pump(w);

        Assert.Equal(2, vm.Editor.Headers.Count);
        Assert.Equal("X-Custom", vm.Editor.Headers[0].Key);
        Assert.Equal("42", vm.Editor.Headers[0].Value);
        Assert.True(vm.Editor.Headers[0].Enabled);

        Assert.Equal("X-Disabled", vm.Editor.Headers[1].Key);
        Assert.Equal("off", vm.Editor.Headers[1].Value);
        Assert.False(vm.Editor.Headers[1].Enabled);

        // Toggle back
        headersButton.Command.Execute(null);
        UiHarness.Pump(w);

        Assert.False(vm.Editor.IsHeadersBulkEdit);
        Assert.Equal("Bulk Edit", headersButton.Content);
        Assert.Equal(Visibility.Visible, headersGrid.Visibility);
        Assert.Equal(Visibility.Collapsed, headersBox.Visibility);
    });
}

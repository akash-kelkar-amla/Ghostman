using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;
using Ghostman.Views;

namespace Ghostman.Tests;

/// <summary>
/// Verifies vertical space optimization and prevention of editor cramping at compact window sizes (820 x 520),
/// resolving defect QA-045 (#143).
/// </summary>
public class CompactWindowLayoutTests
{
    static void SelectTab(DependencyObject d)
    {
        for (; d != null; d = LogicalTreeHelper.GetParent(d))
            if (d is TabItem parentTab) parentTab.IsSelected = true;
    }

    [Fact]
    public void At_minimum_size_scripts_pre_request_box_has_usable_height_resolving_qa_045() =>
        UiHarness.InCompactWindow((w, _) =>
        {
            var preBox = (ScriptTextBox)w.FindName("PreRequestScriptBox");
            SelectTab(preBox);
            UiHarness.Pump(w);

            Assert.True(preBox.ActualHeight >= 70, $"PreRequestScriptBox.ActualHeight was {preBox.ActualHeight}, expected >= 70");
        });

    [Fact]
    public void At_minimum_size_scripts_post_response_box_has_usable_height() =>
        UiHarness.InCompactWindow((w, _) =>
        {
            var postBox = (ScriptTextBox)w.FindName("PostResponseScriptBox");
            SelectTab(postBox);
            UiHarness.Pump(w);

            Assert.True(postBox.ActualHeight >= 70, $"PostResponseScriptBox.ActualHeight was {postBox.ActualHeight}, expected >= 70");
        });

    [Fact]
    public void At_minimum_size_dark_theme_scripts_box_has_usable_height() =>
        UiHarness.InCompactWindow((w, _) =>
        {
            var preBox = (ScriptTextBox)w.FindName("PreRequestScriptBox");
            SelectTab(preBox);
            UiHarness.Pump(w);

            Assert.True(preBox.ActualHeight >= 70, $"PreRequestScriptBox.ActualHeight in Dark theme was {preBox.ActualHeight}, expected >= 70");
        }, theme: ThemeChoice.Dark);

    [Fact]
    public void At_minimum_size_raw_body_box_has_usable_height() =>
        UiHarness.InCompactWindow((w, _) =>
        {
            var rawBox = (FrameworkElement)w.FindName("RawBodyBox");
            SelectTab(rawBox);
            UiHarness.Pump(w);

            Assert.True(rawBox.ActualHeight >= 70, $"RawBodyBox.ActualHeight was {rawBox.ActualHeight}, expected >= 70");
        });

    [Fact]
    public void At_minimum_size_params_grid_has_usable_height_for_rows() =>
        UiHarness.InCompactWindow((w, _) =>
        {
            var paramsGrid = (DataGrid)w.FindName("ParamsGrid");
            SelectTab(paramsGrid);
            UiHarness.Pump(w);

            Assert.True(paramsGrid.ActualHeight >= 70, $"ParamsGrid.ActualHeight was {paramsGrid.ActualHeight}, expected >= 70");
        });

    [Fact]
    public void Responsive_response_pane_allocation_defaults_to_2_to_1_when_empty_and_1_to_1_when_has_response() =>
        UiHarness.InCompactWindow((w, vm) =>
        {
            var splitter = (GridSplitter)w.FindName("ResponseSplitter");
            var grid = (Grid)splitter.Parent;

            // Fresh launch: HasResponse == false
            Assert.False(vm.Response.HasResponse);
            Assert.Equal(2.0, grid.RowDefinitions[0].Height.Value);
            Assert.Equal(1.0, grid.RowDefinitions[2].Height.Value);

            // When response arrives: HasResponse == true
            vm.Response.Show(new ResponseResult(200, "OK", 1, 10, "", "{}", null));
            UiHarness.Pump(w);

            Assert.True(vm.Response.HasResponse);
            Assert.Equal(1.0, grid.RowDefinitions[0].Height.Value);
            Assert.Equal(1.0, grid.RowDefinitions[2].Height.Value);

            // User manual drag override
            vm.StackedSplitRatio = 0.4;
            // Trigger layout recalculation via toggle or direct ratio application
            vm.TogglePaneLayoutCommand.Execute(null);
            UiHarness.Pump(w);
            vm.TogglePaneLayoutCommand.Execute(null);
            UiHarness.Pump(w);

            Assert.Equal(0.4, grid.RowDefinitions[0].Height.Value);
            Assert.Equal(0.6, grid.RowDefinitions[2].Height.Value, 2);
        });

    [Fact]
    public void Conditional_query_params_header_visibility_follows_path_variables() =>
        UiHarness.InCompactWindow((w, vm) =>
        {
            var queryHeader = (TextBlock)w.FindName("QueryParamsHeader");
            Assert.NotNull(queryHeader);

            // No path variables: Query Params header is Collapsed
            vm.Editor.Url = "https://example.com/api/items?test=1";
            UiHarness.Pump(w);
            Assert.False(vm.Editor.HasPathVariables);
            Assert.Equal(Visibility.Collapsed, queryHeader.Visibility);

            // Path variables present: Query Params header becomes Visible
            vm.Editor.Url = "https://example.com/api/items/:id?test=1";
            UiHarness.Pump(w);
            Assert.True(vm.Editor.HasPathVariables);
            Assert.Equal(Visibility.Visible, queryHeader.Visibility);
        });
}

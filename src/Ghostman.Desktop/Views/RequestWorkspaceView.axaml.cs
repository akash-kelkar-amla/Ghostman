using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Threading;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Request editor and response viewer workspace, supporting stacked and side-by-side layouts.
/// </summary>
public partial class RequestWorkspaceView : UserControl
{
    /// <summary>Shows a body type by its Postman name in the Body tab's picker (#221).</summary>
    public static readonly IValueConverter BodyTypeLabel =
        new FuncValueConverter<Ghostman.Core.Models.BodyType, string>(RequestEditorViewModel.BodyTypeLabel);

    MainViewModel? vm;
    ResponseViewModel? watchedResponse;

    public RequestWorkspaceView()
    {
        InitializeComponent();
    }

    public void Wire(MainViewModel viewModel)
    {
        vm = viewModel;
        UrlBox.ImportCurl = text => viewModel.Editor.ImportCurl(text);
        // The global values beside the request's overrides change in the Settings dialog: re-read them on showing the tab.
        RequestTabs.SelectionChanged += (_, _) => { if (RequestTabs.SelectedItem == RequestSettingsTab) viewModel.Editor.RefreshGlobals(); };
        ScriptKindTabs.SelectionChanged += (_, _) => UpdateGenerateTestsButtonVisibility();
        UpdateGenerateTestsButtonVisibility();
        // Enter sends, as in Postman (#212). Enter that picks a {{variable}} suggestion is handled by the box first.
        UrlBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && viewModel.Tabs.Selected?.SendCommand is { } send && send.CanExecute(null))
            {
                send.Execute(null);
                e.Handled = true;
            }
        };
        RequestNameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                viewModel.SaveCommand.Execute(null);
                e.Handled = true;
            }
        };
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                    viewModel.Response.PreviousMatchCommand.Execute(null);
                else
                    viewModel.Response.NextMatchCommand.Execute(null);
                e.Handled = true;
            }
        };
        TestSummaryBadgeButton.Click += (_, _) => ResponseTabs.SelectedItem = TestResultsTab;
        ResponseSplitter.DragCompleted += (_, _) => RecordSplitRatio();
        viewModel.PropertyChanged += OnViewModelChanged;
        WatchResponse();
    }

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.PaneLayout) or nameof(MainViewModel.IsSideBySide): ApplyPaneLayout(); break;
            case nameof(MainViewModel.Response): WatchResponse(); break;
        }
    }

    public void FocusUrlBox() => UrlBox.Focus();

    void UpdateGenerateTestsButtonVisibility() =>
        GenerateTestsFlyoutButton.IsVisible = ScriptKindTabs.SelectedItem == PostResponseScriptTab;

    void CloseGenerateTestsFlyout_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() => GenerateTestsFlyoutButton.Flyout?.Hide());
    }

    void TestInstructionsBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && vm?.Editor.GenerateTestsCommand is { } generate && generate.CanExecute(null))
        {
            generate.Execute(null);
            GenerateTestsFlyoutButton.Flyout?.Hide();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            GenerateTestsFlyoutButton.Flyout?.Hide();
            e.Handled = true;
        }
    }

    internal void WatchResponse()
    {
        if (vm == null) return;
        if (watchedResponse != null) watchedResponse.PropertyChanged -= OnResponseChanged;
        watchedResponse = vm.Response;
        watchedResponse.PropertyChanged += OnResponseChanged;
        ApplyStatusClass();
        ApplyPaneLayout();
        ShowMessagesTab();
        // A GraphQL request opens on its query, which Params would hide.
        if (vm.Tabs.Selected.IsGraphQL && RequestTabs.SelectedIndex == 0) RequestTabs.SelectedItem = RequestBodyTab;
    }

    // A stream brings its messages up; without one the tab is hidden, so it must not stay the selected one.
    void ShowMessagesTab()
    {
        if (vm!.Response.IsStream) ResponseTabs.SelectedItem = ResponseMessagesTab;
        else if (ResponseTabs.SelectedItem == ResponseMessagesTab) ResponseTabs.SelectedItem = ResponseBodyTab;
    }

    void ApplyStatusClass()
    {
        if (vm == null) return;
        var text = vm.Response.Status;
        var statusClass = text is { Length: > 0 }
            ? text.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) ? "serverError"
            : text[0] switch
            {
                '2' => "ok",
                '3' => "redirect",
                '4' => "clientError",
                '5' => "serverError",
                _ => null,
            }
            : null;
        StatusText.Classes.Set("ok", statusClass == "ok");
        StatusText.Classes.Set("redirect", statusClass == "redirect");
        StatusText.Classes.Set("clientError", statusClass == "clientError");
        StatusText.Classes.Set("serverError", statusClass == "serverError");
    }

    void OnResponseChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (vm == null) return;
        if (e.PropertyName == nameof(ResponseViewModel.IsStream)) ShowMessagesTab();
        // Follow a stream until the user picks a message to read.
        if (e.PropertyName == nameof(ResponseViewModel.MessagesHeader) && vm!.Response is { SelectedMessage: null, Messages.Count: > 0 and var count })
            StreamMessagesList.ScrollIntoView(count - 1);
        if (e.PropertyName == nameof(ResponseViewModel.HasResponse)) Dispatcher.UIThread.Post(ApplyPaneLayout);
        if (e.PropertyName == nameof(ResponseViewModel.CurrentTreeMatch) && vm.Response.CurrentTreeMatch is { } match)
            Dispatcher.UIThread.Post(() => ResponseTree.ScrollIntoView(match));   // after the list has the expanded lines
        if (e.PropertyName is nameof(ResponseViewModel.Status) or null or "")
        {
            ApplyStatusClass();
            Dispatcher.UIThread.Post(() => AutomationProperties.SetName(StatusText, vm.Response.Status));
        }
    }

    internal void RecordSplitRatio()
    {
        if (vm == null) return;
        if (vm.IsSideBySide)
        {
            double w0 = RequestPane.Bounds.Width, w2 = ResponsePane.Bounds.Width;
            if (w0 > 0 && w2 > 0) vm.SideBySideSplitRatio = Math.Clamp(w0 / (w0 + w2), 0.1, 0.9);
        }
        else
        {
            double h0 = RequestPane.Bounds.Height, h2 = ResponsePane.Bounds.Height;
            if (h0 > 0 && h2 > 0) vm.StackedSplitRatio = Math.Clamp(h0 / (h0 + h2), 0.1, 0.9);
        }
    }

    internal void ApplyPaneLayout()
    {
        if (vm == null) return;
        var rows = WorkspaceGrid.RowDefinitions;
        var cols = WorkspaceGrid.ColumnDefinitions;
        if (vm.IsSideBySide)
        {
            var ratio = vm.SideBySideSplitRatio ?? 0.5;
            Set(rows[0], new GridLength(1, GridUnitType.Star), 0);
            Set(rows[1], new GridLength(0), 0);
            Set(rows[2], new GridLength(0), 0);
            Set(cols[0], new GridLength(ratio, GridUnitType.Star), 360);
            Set(cols[1], GridLength.Auto, 0);
            Set(cols[2], new GridLength(1 - ratio, GridUnitType.Star), 360);
            Place(ResponseSplitter, 0, 1);
            Place(ResponsePane, 0, 2);
            (ResponseSplitter.Width, ResponseSplitter.Height, ResponseSplitter.ResizeDirection) = (8, double.NaN, GridResizeDirection.Columns);
        }
        else
        {
            var request = vm.StackedSplitRatio ?? (vm.Response.HasResponse ? 0.5 : 2.0 / 3);
            Set(cols[0], new GridLength(1, GridUnitType.Star), 0);
            Set(cols[1], new GridLength(0), 0);
            Set(cols[2], new GridLength(0), 0);
            Set(rows[0], new GridLength(request, GridUnitType.Star), 120);
            Set(rows[1], GridLength.Auto, 0);
            Set(rows[2], new GridLength(1 - request, GridUnitType.Star), 120);
            Place(ResponseSplitter, 1, 0);
            Place(ResponsePane, 2, 0);
            (ResponseSplitter.Width, ResponseSplitter.Height, ResponseSplitter.ResizeDirection) = (double.NaN, 8, GridResizeDirection.Rows);
        }
    }

    static void Set(RowDefinition row, GridLength height, double min) => (row.Height, row.MinHeight) = (height, min);
    static void Set(ColumnDefinition col, GridLength width, double min) => (col.Width, col.MinWidth) = (width, min);
    static void Place(Control control, int row, int column) { Grid.SetRow(control, row); Grid.SetColumn(control, column); }
}

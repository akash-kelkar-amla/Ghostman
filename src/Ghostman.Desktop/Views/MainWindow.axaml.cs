using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Desktop.Themes;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// The shell window (ADR 0059): theme, pane orientation and split, window placement, autosave and a close that never
/// drops unsaved work silently. Feature regions are filled by step 5.3.
/// </summary>
public partial class MainWindow : Window
{

    readonly MainViewModel vm;
    readonly DispatcherTimer autoSave = new() { Interval = TimeSpan.FromSeconds(3) };
    bool closeConfirmed;

    public MainWindow(MainViewModel vm)
    {
        this.vm = vm;
        DataContext = vm;
        InitializeComponent();
        VariableTextBox.SetSource(this, vm.Variables);
        VariableTextBox.SetHeaderNames(this, vm.HeaderNames);
        Sidebar.Wire(vm, () => this);
        RequestWorkspace.Wire(vm);

        ThemeVariants.Use(vm.Theme);
        ApplyEditorSettings();
        vm.SettingsRequested += () => vm.Tabs.OpenSettings();
        vm.CodeRequested += code => _ = new CodeDialog(code).ShowDialog(this);
        vm.PropertyChanged += OnViewModelChanged;
        WireTabs();
        WireSave();
        WireResponse();
        WireEnvironments();
        WireSharing();

        RestorePlacement();
        PositionChanged += (_, _) => RememberNormalBounds();
        Resized += (_, _) => RememberNormalBounds();

        vm.ShowSaveError = message => _ = MessageDialog.Show(this, message);
        vm.AskDataFilePathAsync = async () =>
        {
            if (!StorageProvider.CanOpen) return null;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select iteration data file",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Data files (CSV, JSON)") { Patterns = ["*.csv", "*.json"] },
                    FilePickerFileTypes.All,
                ],
            });
            return files.FirstOrDefault()?.TryGetLocalPath();
        };
        vm.AskBinaryFilePathAsync = async () =>
        {
            if (!StorageProvider.CanOpen) return null;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select binary file to upload",
                AllowMultiple = false,
            });
            return files.FirstOrDefault()?.TryGetLocalPath();
        };
        vm.Updates.OpenUrl = url => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        Opened += async (_, _) =>
        {
            try
            {
                RememberNormalBounds();
                if (vm.StartupWarning is { } warning) await MessageDialog.Show(this, warning);
                _ = vm.Updates.CheckOnStartupAsync();
            }
            catch (Exception) { }
        };

        // Autosave (ADR 0022): the store skips the write when nothing changed.
        autoSave.Tick += (_, _) => vm.AutoSave();
        autoSave.Start();
        Closing += OnClosing;
    }

    /// <summary>Code editor font, size and wrap from Settings, for every editor in every window (App.axaml styles read them).</summary>
    void ApplyEditorSettings()
    {
        if (Application.Current is not { } app) return;
        app.Resources["EditorFont"] = new Avalonia.Media.FontFamily($"{vm.EditorFont}, Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace");
        app.Resources["EditorFontSize"] = (double)vm.EditorFontSize;
        app.Resources["EditorWordWrap"] = vm.WordWrap;
    }

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.Theme): ThemeVariants.Use(vm.Theme); break;
            case nameof(MainViewModel.EditorFont) or nameof(MainViewModel.EditorFontSize) or nameof(MainViewModel.WordWrap): ApplyEditorSettings(); break;
        }
    }

    // ---- Save and Save As (ADR 0059 amendment 1, ADR 0060) ----

    void WireSave()
    {
        vm.AskSaveTarget = dialog => SaveRequestDialog.Show(this, dialog);
    }

    // ---- Response Viewer (ADR 0061) ----

    void WireResponse()
    {
        vm.SetClipboardText = text =>
        {
            if (Clipboard is { } clipboard)
                Dispatcher.UIThread.Post(() => _ = clipboard.SetTextAsync(text));
        };

        vm.AskRename = current => TextPromptDialog.Ask(this, "Rename response", "Name", current);

        vm.AskExportPath = async suggested =>
        {
            if (!StorageProvider.CanSave) return null;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export response body",
                SuggestedFileName = suggested,
            });
            return file?.Path.LocalPath;
        };
    }

    // ---- Close: save first; if saving fails, ask before anything is lost (ADR 0022). ----

    async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (closeConfirmed) return;
        autoSave.Stop();
        RequestWorkspace.RecordSplitRatio();
        SavePlacement();
        if (vm.Persist() is not { } error) return;

        e.Cancel = true; // the question is asked after this handler returns
        try
        {
            if (await MessageDialog.Show(this, error + "\n\nClose anyway? Changes since the last successful save will be lost.", yesNo: true))
            {
                closeConfirmed = true;
                Close();
            }
            else autoSave.Start();
        }
        catch (Exception)
        {
            autoSave.Start();
        }
    }

    /// <summary>
    /// Searches this window's name scope first, then the extracted <see cref="Sidebar"/> and
    /// <see cref="RequestWorkspace"/> user controls so callers (and tests) can resolve named controls uniformly.
    /// </summary>
    public T? FindControl<T>(string name) where T : Control =>
        NameScope.GetNameScope(this)?.Find<T>(name)
        ?? Sidebar?.FindControl<T>(name)
        ?? RequestWorkspace?.FindControl<T>(name);
}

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
        AuthEditor.SetOAuth2TokenHandler(this, auth => vm.RequestOAuth2TokenAsync(auth));
        Sidebar.Wire(vm, () => this);
        RequestWorkspace.Wire(vm);

        ThemeVariants.Use(vm.Theme);
        ApplyEditorSettings();
        vm.SettingsRequested += () => vm.Tabs.OpenSettings();
        vm.PostToUi = action => Dispatcher.UIThread.Post(action);
        vm.CodeRequested += code => _ = new CodeDialog(code).ShowDialog(this);
        vm.AttachPrompts(new AvaloniaWorkspacePrompts(this));
        vm.PropertyChanged += OnViewModelChanged;
        WireTabs();
        WireEnvironments();
        WireSharing();

        RestorePlacement();
        Loaded += (_, _) => UpdateSidebarConstraints();
        SizeChanged += (_, _) => UpdateSidebarConstraints();
        PositionChanged += (_, _) => RememberNormalBounds();
        Resized += (_, _) => RememberNormalBounds();

        vm.Updates.OpenUrl = url => { if (Ghostman.Core.Security.WebLinks.UpdatePage(url) is { } page) Shell.OpenWithShell(page.AbsoluteUri); };   // https://github.com only (#235)
        Opened += async (_, _) =>
        {
            try
            {
                RememberNormalBounds();
                if (vm.StartupWarning is { } warning)
                {
                    if (vm.IsNewerDataVersion)
                        await HandleNewerDataVersion(warning);
                    else
                        await MessageDialog.Show(this, warning, details: vm.StartupWarningDetails);
                }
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
            case nameof(MainViewModel.IsSidebarCollapsed): ApplySidebar(); break;
            case nameof(MainViewModel.EditorFont) or nameof(MainViewModel.EditorFontSize) or nameof(MainViewModel.WordWrap): ApplyEditorSettings(); break;
        }
    }

    // ---- Close: save first; if saving fails, ask before anything is lost (ADR 0022). ----

    async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (closeConfirmed) return;
        autoSave.Stop();
        vm.StopAllMocks();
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

    async Task HandleNewerDataVersion(string warning)
    {
        var choice = await MessageDialog.ShowNewerVersion(this, warning, vm.StartupWarningDetails, vm.CanRestoreBackup);
        if (choice == MessageDialog.NewerVersionChoice.CheckForUpdates)
        {
            vm.Tabs.OpenSettings();
            if (vm.Updates.CheckForUpdatesCommand.CanExecute(null))
                await vm.Updates.CheckForUpdatesCommand.ExecuteAsync(null);
        }
        else if (choice == MessageDialog.NewerVersionChoice.RestoreBackup)
        {
            var confirmed = await MessageDialog.Show(
                this,
                "Restore your previous data?\n\nAny changes made in the newer version won't be included, though a copy of the newer file will be kept. Ghostman will restart.",
                yesNo: true);
            if (!confirmed) return;
            try
            {
                vm.RestoreBackup();
                vm.RestartRequested?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await MessageDialog.Show(this, "Could not restore the previous backup.", details: ex.Message);
            }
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

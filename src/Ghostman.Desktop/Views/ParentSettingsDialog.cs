using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Modal dialog for collection or folder authorization, scripts, and collection variables (ADR 0036).
/// </summary>
public sealed class ParentSettingsDialog : Window
{
    readonly ParentSettingsViewModel settings;
    readonly CodeEditor preRequestEditor;
    readonly CodeEditor postResponseEditor;
    readonly VariablesGrid? varsGrid;
    readonly TabControl tabs;

    public TabControl SettingsTabsControl => tabs;
    public CodeEditor PreRequestEditor => preRequestEditor;
    public CodeEditor PostResponseEditor => postResponseEditor;
    public VariablesGrid? VariablesGridControl => varsGrid;

    public ParentSettingsDialog(ParentSettingsViewModel settings)
    {
        NameScope.SetNameScope(this, new NameScope());
        this.settings = settings;
        DataContext = settings;
        Title = settings.Title;
        Width = 760;
        Height = 520;
        MinWidth = 560;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();

        tabs = new TabControl { Name = "SettingsTabs" };

        // 1. Authorization Tab
        var authTab = new TabItem { Header = "Authorization", Name = "ParentAuthTab" };
        var authStack = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        var authNote = new TextBlock
        {
            Text = "Used by every request inside whose own Auth Type is \"Inherit auth from parent\".",
            TextWrapping = TextWrapping.Wrap,
        };
        authNote[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        var authEditor = new AuthEditor { Name = "ParentAuth", DataContext = settings.Auth };
        authStack.Children.AddRange(new Control[] { authNote, authEditor });
        authTab.Content = authStack;
        tabs.Items.Add(authTab);

        // 2. Pre-request Script Tab
        var preTab = new TabItem { Header = "Pre-request script", Name = "ParentPreRequestTab" };
        var preDock = new DockPanel { Margin = new Thickness(12) };
        var preNote = new TextBlock
        {
            Text = "Runs before every request inside, before the request's own script: the collection's first, then each folder's from the outside in. A failing script stops the send. Ctrl+Space suggests.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        preNote[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        DockPanel.SetDock(preNote, Dock.Top);
        preRequestEditor = new CodeEditor
        {
            Name = "ParentPreRequestBox",
            TextBinding = settings.PreRequestScript,
            ColouredText = settings.PreRequestScriptColoured,
            EnableVariableCompletion = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace"),
            FontSize = 13,
        };
        preRequestEditor.TextChanged += (_, _) => settings.PreRequestScript = preRequestEditor.TextBinding ?? "";
        preDock.Children.AddRange(new Control[] { preNote, preRequestEditor });
        preTab.Content = preDock;
        tabs.Items.Add(preTab);

        // 3. Post-response Script Tab
        var postTab = new TabItem { Header = "Post-response script", Name = "ParentPostResponseTab" };
        var postDock = new DockPanel { Margin = new Thickness(12) };
        var postNote = new TextBlock
        {
            Text = "Runs after the response of every request inside, in the same order: gm.test(...) results show under Test Results, console.log(...) under Console.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        postNote[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        DockPanel.SetDock(postNote, Dock.Top);
        postResponseEditor = new CodeEditor
        {
            Name = "ParentPostResponseBox",
            TextBinding = settings.PostResponseScript,
            ColouredText = settings.PostResponseScriptColoured,
            EnableVariableCompletion = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace"),
            FontSize = 13,
        };
        postResponseEditor.TextChanged += (_, _) => settings.PostResponseScript = postResponseEditor.TextBinding ?? "";
        postDock.Children.AddRange(new Control[] { postNote, postResponseEditor });
        postTab.Content = postDock;
        tabs.Items.Add(postTab);

        // 4. Variables Tab (Collections only)
        TabItem? varsTab = null;
        if (settings.IsCollection && settings.Variables != null)
        {
            varsTab = new TabItem { Header = "Variables", Name = "ParentVariablesTab" };
            var varsDock = new DockPanel { Margin = new Thickness(12) };
            var varsNote = new TextBlock
            {
                Text = "Lookup order: the active environment, then the collection's variables, then the globals. Secrets are masked and left out of exports.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
            };
            varsNote[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
            DockPanel.SetDock(varsNote, Dock.Top);
            varsGrid = new VariablesGrid
            {
                Name = "ParentVariables",
                ItemsSource = settings.Variables,
            };
            varsDock.Children.AddRange(new Control[] { varsNote, varsGrid });
            varsTab.Content = varsDock;
            tabs.Items.Add(varsTab);
        }

        // Register NameScope
        var scope = NameScope.GetNameScope(this)!;
        scope.Register("SettingsTabs", tabs);
        scope.Register("ParentAuthTab", authTab);
        scope.Register("ParentPreRequestTab", preTab);
        scope.Register("ParentPreRequestBox", preRequestEditor);
        scope.Register("ParentPostResponseTab", postTab);
        scope.Register("ParentPostResponseBox", postResponseEditor);
        if (varsGrid != null && varsTab != null)
        {
            scope.Register("ParentVariablesTab", varsTab);
            scope.Register("ParentVariables", varsGrid);
        }

        // Bottom dock
        var bottomDock = new DockPanel { Margin = new Thickness(12, 8, 12, 12) };
        var closeButton = new Button
        {
            Name = "CloseButton",
            Content = "Close",
            MinWidth = 80,
            IsCancel = true,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        closeButton.Click += (_, _) => Close();
        DockPanel.SetDock(closeButton, Dock.Right);

        var bottomNote = new TextBlock
        {
            Text = "Applies to every request inside. Changes are kept when you close this window.",
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 12, 0),
        };
        bottomNote[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        bottomDock.Children.AddRange(new Control[] { closeButton, bottomNote });

        var root = new DockPanel();
        DockPanel.SetDock(bottomDock, Dock.Bottom);
        root.Children.AddRange(new Control[] { bottomDock, tabs });
        Content = root;

        Closing += (_, _) =>
        {
            settings.PreRequestScript = preRequestEditor.TextBinding ?? "";
            settings.PostResponseScript = postResponseEditor.TextBinding ?? "";
            settings.Apply();
        };
    }
}

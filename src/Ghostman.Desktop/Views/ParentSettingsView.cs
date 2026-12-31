using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Tab view for collection or folder authorization, scripts, and collection variables (ADR 0036).
/// </summary>
public sealed class ParentSettingsView : UserControl
{
    readonly TextBlock titleText;
    readonly AuthEditor authEditor;
    readonly CodeEditor preRequestEditor;
    readonly CodeEditor postResponseEditor;
    readonly VariablesGrid varsGrid;
    readonly TabItem varsTab;
    readonly TabControl tabs;
    bool syncing;

    public TabControl SettingsTabsControl => tabs;
    public CodeEditor PreRequestEditor => preRequestEditor;
    public CodeEditor PostResponseEditor => postResponseEditor;
    public VariablesGrid VariablesGridControl => varsGrid;

    public ParentSettingsView()
    {
        NameScope.SetNameScope(this, new NameScope());

        titleText = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var subtitle = new TextBlock
        {
            Text = "Applies to every request inside. Changes are saved automatically.",
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 0, 0, 0),
        };
        subtitle[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();

        var header = new DockPanel { Margin = new Thickness(2, 2, 2, 8) };
        DockPanel.SetDock(titleText, Dock.Left);
        header.Children.Add(titleText);
        header.Children.Add(subtitle);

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
        authEditor = new AuthEditor { Name = "ParentAuth" };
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
            EnableVariableCompletion = true,
            EnableScriptCompletion = true,
        };
        preRequestEditor.TextChanged += (_, _) =>
        {
            if (!syncing && DataContext is ParentSettingsViewModel settings)
            {
                settings.PreRequestScript = preRequestEditor.TextBinding ?? "";
                preRequestEditor.ColouredText = settings.PreRequestScriptColoured;
            }
        };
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
            EnableVariableCompletion = true,
            EnableScriptCompletion = true,
        };
        postResponseEditor.TextChanged += (_, _) =>
        {
            if (!syncing && DataContext is ParentSettingsViewModel settings)
            {
                settings.PostResponseScript = postResponseEditor.TextBinding ?? "";
                postResponseEditor.ColouredText = settings.PostResponseScriptColoured;
            }
        };
        postDock.Children.AddRange(new Control[] { postNote, postResponseEditor });
        postTab.Content = postDock;
        tabs.Items.Add(postTab);

        // 4. Variables Tab (Collections only)
        varsTab = new TabItem { Header = "Variables", Name = "ParentVariablesTab", IsVisible = false };
        var varsDock = new DockPanel { Margin = new Thickness(12) };
        var varsNote = new TextBlock
        {
            Text = "Lookup order: the active environment, then the collection's variables, then the globals. Requests and scripts use the current value; exports and sync carry only the initial one, and never a secret.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        varsNote[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        DockPanel.SetDock(varsNote, Dock.Top);
        varsGrid = new VariablesGrid { Name = "ParentVariables" };
        varsDock.Children.AddRange(new Control[] { varsNote, varsGrid });
        varsTab.Content = varsDock;
        tabs.Items.Add(varsTab);

        var scope = NameScope.GetNameScope(this)!;
        scope.Register("SettingsTabs", tabs);
        scope.Register("ParentAuthTab", authTab);
        scope.Register("ParentAuth", authEditor);
        scope.Register("ParentPreRequestTab", preTab);
        scope.Register("ParentPreRequestBox", preRequestEditor);
        scope.Register("ParentPostResponseTab", postTab);
        scope.Register("ParentPostResponseBox", postResponseEditor);
        scope.Register("ParentVariablesTab", varsTab);
        scope.Register("ParentVariables", varsGrid);

        var root = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(tabs);
        Content = root;

        DataContextChanged += (_, _) => LoadFromContext();
    }

    void LoadFromContext()
    {
        if (DataContext is not ParentSettingsViewModel settings) return;
        syncing = true;
        try
        {
            titleText.Text = settings.Title;
            authEditor.DataContext = settings.Auth;
            preRequestEditor.TextBinding = settings.PreRequestScript;
            preRequestEditor.ColouredText = settings.PreRequestScriptColoured;
            postResponseEditor.TextBinding = settings.PostResponseScript;
            postResponseEditor.ColouredText = settings.PostResponseScriptColoured;
            varsTab.IsVisible = settings.IsCollection && settings.Variables != null;
            varsGrid.ItemsSource = settings.Variables;
        }
        finally
        {
            syncing = false;
        }
    }
}

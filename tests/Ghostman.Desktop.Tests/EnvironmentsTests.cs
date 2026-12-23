using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

/// <summary>Environments and variables in the shown window (step 5.3, RQ-5.3.4.1-4): picker, Quick Look, dialogs.</summary>
public class EnvironmentsTests
{
    static (MainWindow Window, MainViewModel Vm) Shown()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm);
    }

    static void Click(Button button)
    {
        if (button.Command is { } command) command.Execute(button.CommandParameter);
        else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    static T Dialog<T>(Window owner) where T : Window
    {
        Dispatcher.UIThread.RunJobs();
        return owner.OwnedWindows.OfType<T>().Single();
    }

    static Task Answer(MainWindow window, string text)
    {
        var prompt = Dialog<TextPromptDialog>(window);
        Named<TextBox>(prompt, "PromptInput").Text = text;
        Click(Named<Button>(prompt, "OkButton"));
        Dispatcher.UIThread.RunJobs();
        return Task.CompletedTask;
    }

    [AvaloniaFact]
    public void Picker_lists_environments_and_the_x_goes_back_to_no_environment()
    {
        var (window, vm) = Shown();
        var picker = window.FindControl<ComboBox>("EnvironmentPicker")!;
        var none = window.FindControl<Button>("NoEnvironmentButton")!;
        vm.Environments.Items.Add(new EnvironmentSet { Name = "Staging" });

        Assert.Equal(["Development", "Staging"], picker.Items.Cast<EnvironmentSet>().Select(e => e.Name));
        Assert.Same(vm.Environments.Selected, picker.SelectedItem);
        Assert.Equal("No environment", picker.PlaceholderText);
        Assert.True(none.IsVisible);

        picker.SelectedItem = vm.Environments.Items[1];
        Assert.Equal("Staging", vm.Environments.Selected!.Name);

        Click(none);
        Assert.Null(vm.Environments.Selected);
        Assert.Null(picker.SelectedItem);
        Assert.False(none.IsVisible);
        Assert.False(vm.Variables.IsKnown("host")); // no environment: its variables are no longer in scope
        window.Close();
    }

    /// <summary>Opens the picker's drop-down and returns its footer: the separator and the Environment Settings button.</summary>
    static (Separator Separator, Button Settings) OpenPicker(MainWindow window)
    {
        var picker = window.FindControl<ComboBox>("EnvironmentPicker")!;
        picker.Focus();
        picker.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        var popup = picker.GetVisualDescendants().OfType<Popup>().Single();
        return (Named<Separator>(popup.Child!, "EnvironmentSettingsSeparator"), Named<Button>(popup.Child!, "EnvironmentSettingsButton"));
    }

    static void OpenEnvironmentSettings(MainWindow window)
    {
        var settings = OpenPicker(window).Settings;
        var root = TopLevel.GetTopLevel(settings)!;
        var center = settings.TranslatePoint(new Point(settings.Bounds.Width / 2, settings.Bounds.Height / 2), root)!.Value;
        root.MouseDown(center, MouseButton.Left);
        root.MouseUp(center, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.FindControl<ComboBox>("EnvironmentPicker")!.IsDropDownOpen);
    }

    static void Press(Control target, PhysicalKey key)
    {
        TopLevel.GetTopLevel(target)!.KeyPressQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Picker_drop_down_ends_with_environment_settings_after_a_separator()
    {
        var (window, vm) = Shown();
        var picker = window.FindControl<ComboBox>("EnvironmentPicker")!;
        var (separator, settings) = OpenPicker(window);
        var last = picker.ContainerFromIndex(picker.ItemCount - 1)!;
        double Top(Control c) => c.TranslatePoint(default, TopLevel.GetTopLevel(settings)!)!.Value.Y;

        Assert.True(separator.IsEffectivelyVisible);
        Assert.True(Top(last) + last.Bounds.Height <= Top(separator));
        Assert.True(Top(separator) < Top(settings));
        Assert.Contains(settings.GetVisualDescendants(), c => c is Icon { Data: not null });
        var text = settings.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Environment Settings");
        var name = last.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Development");
        double Left(Control c) => c.TranslatePoint(default, TopLevel.GetTopLevel(settings)!)!.Value.X;
        Assert.Equal(Left(name), Left(text), 0.5);
        Assert.Equal(last.Bounds.Height, settings.Bounds.Height, 1.0);

        // A font with shorter lines than the 16 px icon (macOS) keeps the rows equal.
        foreach (var t in last.GetVisualDescendants().Concat(settings.GetVisualDescendants()).OfType<TextBlock>()) t.FontSize = 8;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(settings.Bounds.Height, last.Bounds.Height, 1.0);
        Assert.Equal(Top(last) + last.Bounds.Height / 2, Top(name) + name.Bounds.Height / 2, 1.0);
        picker.IsDropDownOpen = false;
        window.Close();
    }

    [AvaloniaFact]
    public void Picker_without_environments_offers_only_environment_settings()
    {
        var (window, vm) = Shown();
        vm.Environments.Items.Clear();
        Dispatcher.UIThread.RunJobs();

        var (separator, settings) = OpenPicker(window);
        Assert.False(separator.IsVisible);
        Assert.True(settings.IsEffectivelyVisible);

        OpenEnvironmentSettings(window);
        Assert.True(vm.Tabs.Selected.IsEnvironments);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Arrow_keys_reach_environment_settings_and_enter_opens_it(bool hasEnvironments)
    {
        var (window, vm) = Shown();
        if (!hasEnvironments) vm.Environments.Items.Clear();
        Dispatcher.UIThread.RunJobs();
        var active = vm.Environments.Selected;
        var settings = OpenPicker(window).Settings;

        Press(settings, PhysicalKey.ArrowDown);
        Assert.True(settings.IsFocused);
        if (hasEnvironments)
        {
            Press(settings, PhysicalKey.ArrowUp);
            Assert.True(window.FindControl<ComboBox>("EnvironmentPicker")!.ContainerFromIndex(0)!.IsFocused);
            Press(settings, PhysicalKey.ArrowDown);
        }
        Press(settings, PhysicalKey.Enter);

        Assert.True(vm.Tabs.Selected.IsEnvironments);
        Assert.Same(active, vm.Environments.Selected);
        Assert.False(window.FindControl<ComboBox>("EnvironmentPicker")!.IsDropDownOpen);
        window.Close();
    }

    [AvaloniaFact]
    public void Quick_look_shows_the_three_scopes_masks_secrets_and_copies_a_value()
    {
        var (window, vm) = Shown();
        vm.Environments.Selected!.Vars.Add(new Variable { Key = "apiKey", Value = "hidden", Secret = true });
        vm.Variables.Globals.Add(new Variable { Key = "region", Value = "eu" });
        string? copied = null;
        vm.SetClipboardText = text => copied = text;
        var button = window.FindControl<Button>("QuickLookButton")!;
        button.Flyout!.ShowAt(button);
        Dispatcher.UIThread.RunJobs();

        var panel = (Control)((Flyout)button.Flyout).Content!;
        var envRows = Named<ItemsControl>(panel, "QuickLookEnvironmentVars");
        Assert.Equal(["host", "userId", "token", "apiKey"], envRows.Items.Cast<Variable>().Select(v => v.Key));
        var secretRow = envRows.ContainerFromIndex(3)!;
        var shown = secretRow.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToArray();
        Assert.Contains("••••••••", shown);
        Assert.DoesNotContain("hidden", shown);
        Assert.Equal(["region"], Named<ItemsControl>(panel, "QuickLookGlobalVars").Items.Cast<Variable>().Select(v => v.Key));
        Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Unsaved requests have no collection scope." && t.IsEffectivelyVisible);

        var copy = envRows.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CopyVariableButton");
        copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("https://api.example.com", copied);
        button.Flyout.Hide();
        window.Close();
    }

    [AvaloniaFact]
    public void Manage_opens_a_single_environments_tab_on_the_active_environment()
    {
        var (window, vm) = Shown();
        var envTabCountBefore = vm.Tabs.Items.Count;

        OpenEnvironmentSettings(window);
        var view = window.FindControl<EnvironmentsView>("EnvironmentsTabView")!;
        Assert.True(view.IsVisible);
        Assert.True(vm.Tabs.Selected.IsEnvironments);
        Assert.Equal(envTabCountBefore + 1, vm.Tabs.Items.Count);

        var list = Named<ListBox>(view, "EnvironmentList");
        var grid = Named<VariablesGrid>(view, "EnvironmentVariables");

        Assert.Same(vm.Environments.Selected, list.SelectedItem);
        Assert.Same(vm.Environments.Selected!.Vars, grid.ItemsSource);
        Assert.True(grid.IsVisible);
        Assert.False(Named<StackPanel>(view, "EnvironmentEmptyState").IsVisible);

        // Switching to another tab and clicking Manage again focuses the existing Environments tab.
        vm.Tabs.Selected = vm.Tabs.Items[0];
        Dispatcher.UIThread.RunJobs();
        OpenEnvironmentSettings(window);
        Assert.True(vm.Tabs.Selected.IsEnvironments);
        Assert.Equal(envTabCountBefore + 1, vm.Tabs.Items.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void The_grid_edits_initial_and_current_values_apart()
    {
        var variable = new Variable { Key = "token", Initial = "a", Value = "a" };
        var grid = new VariablesGrid { ItemsSource = [variable] };
        var window = new Window { Width = 800, Height = 300, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        TextBox Box(string name) => grid.GetVisualDescendants().OfType<TextBox>()
            .Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == name);
        var initial = Box("Variable initial value");
        var current = Box("Variable current value");

        initial.Text = "b"; // in step: current follows
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("b", "b", "b"), (variable.Initial, variable.Value, current.Text));

        current.Text = "mine";
        Dispatcher.UIThread.RunJobs();
        initial.Text = "c"; // overridden: current stays
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("c", "mine", "mine"), (variable.Initial, variable.Value, current.Text));
        window.Close();
    }

    [AvaloniaFact]
    public async Task New_environment_asks_its_name_adds_it_and_opens_it_in_the_tab()
    {
        var (window, vm) = Shown();

        vm.Environments.NewEnvironmentCommand.Execute(null);
        await Answer(window, "Staging");

        var created = vm.Environments.Items.Single(e => e.Name == "Staging");
        Assert.Same(created, vm.Environments.Editing);
        Assert.True(vm.Tabs.Selected.IsEnvironments);
        var view = window.FindControl<EnvironmentsView>("EnvironmentsTabView")!;
        Assert.Same(created, Named<ListBox>(view, "EnvironmentList").SelectedItem);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task New_environment_button_in_the_settings_tab_creates_and_opens_one(bool hasEnvironments)
    {
        var (window, vm) = Shown();
        if (!hasEnvironments) vm.Environments.Items.Clear();
        OpenEnvironmentSettings(window);
        var tabs = vm.Tabs.Items.Count;
        var active = vm.Environments.Selected;
        var view = window.FindControl<EnvironmentsView>("EnvironmentsTabView")!;
        var button = Named<Button>(view, "NewEnvButton");
        Assert.True(button.IsEffectivelyVisible);
        Assert.Contains(button.GetVisualDescendants(), c => c is Icon { Data: not null });

        Click(button);
        await Answer(window, "Staging");

        var created = vm.Environments.Items.Single(e => e.Name == "Staging");
        Assert.Same(created, Named<ListBox>(view, "EnvironmentList").SelectedItem);
        Assert.Same(created.Vars, Named<VariablesGrid>(view, "EnvironmentVariables").ItemsSource);
        Assert.Same(active, vm.Environments.Selected);
        Assert.Equal(tabs, vm.Tabs.Items.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Import_and_globals_together_are_as_wide_as_new_environment()
    {
        var (window, _) = Shown();
        OpenEnvironmentSettings(window);
        var view = window.FindControl<EnvironmentsView>("EnvironmentsTabView")!;
        Rect Area(string name)
        {
            var button = Named<Button>(view, name);
            return new Rect(button.TranslatePoint(default, view)!.Value, button.Bounds.Size);
        }
        var (create, import, globals) = (Area("NewEnvButton"), Area("ImportEnvButton"), Area("GlobalsButton"));

        Assert.Equal(create.Left, import.Left, 0.5);
        Assert.Equal(create.Right, globals.Right, 0.5);
        Assert.Equal(import.Width, globals.Width, 1.0);
        Assert.Equal(import.Top, globals.Top, 0.5);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task New_environment_prompt_rejects_a_blank_name_and_stays_open(string blank)
    {
        var (window, vm) = Shown();
        var count = vm.Environments.Items.Count;
        vm.Environments.NewEnvironmentCommand.Execute(null);
        var prompt = Dialog<TextPromptDialog>(window);
        var error = Named<TextBlock>(prompt, "PromptError");
        Assert.Contains(prompt.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Environment Name");
        Assert.Equal(420, prompt.Bounds.Width);
        Assert.Equal(WindowStartupLocation.CenterScreen, prompt.WindowStartupLocation);
        Assert.False(error.IsVisible);

        await Answer(window, blank);
        Assert.Same(prompt, Dialog<TextPromptDialog>(window));
        Assert.True(error.IsVisible);
        Assert.Equal("Environment Name is required.", error.Text);
        Assert.Equal(count, vm.Environments.Items.Count);

        Named<TextBox>(prompt, "PromptInput").Text = "S";
        Dispatcher.UIThread.RunJobs();
        Assert.False(error.IsVisible);

        await Answer(window, "Staging");
        Assert.Empty(window.OwnedWindows);
        Assert.Single(vm.Environments.Items, e => e.Name == "Staging");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Row_menu_renames_and_delete_asks_first()
    {
        var (window, vm) = Shown();
        var dev = vm.Environments.Selected!;
        vm.Environments.EditCommand.Execute(dev);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var view = window.FindControl<EnvironmentsView>("EnvironmentsTabView")!;
        var row = Named<ListBox>(view, "EnvironmentList").ContainerFromIndex(0)!;
        var menu = row.ContextMenu!.Items.OfType<MenuItem>().ToArray();
        MenuIconTests.AllHaveIcons(menu);
        Assert.Equal(["Set as default", "Rename", "Export", "Delete"], menu.Select(m => (string)m.Header!));

        menu[1].Command!.Execute(menu[1].CommandParameter);
        await Answer(window, "Dev");
        Assert.Equal("Dev", dev.Name);

        foreach (var (answer, kept) in new[] { ("NoButton", true), ("YesButton", false) })
        {
            menu[3].Command!.Execute(menu[3].CommandParameter);
            var question = Dialog<MessageDialog>(window);
            Assert.Contains("Delete the environment \"Dev\"", question.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text);
            Click(Named<Button>(question, answer));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(kept, vm.Environments.Items.Contains(dev));
        }
        Assert.Null(vm.Environments.Selected);
        Assert.True(Named<StackPanel>(view, "EnvironmentEmptyState").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Globals_button_opens_the_global_variables_over_the_environments_tab()
    {
        var (window, vm) = Shown();
        vm.Environments.EditCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var view = window.FindControl<EnvironmentsView>("EnvironmentsTabView")!;

        Click(Named<Button>(view, "GlobalsButton"));

        var globals = Dialog<VariablesDialog>(window);
        Assert.Equal("Global variables", globals.Title);
        Assert.Same(vm.Variables.Globals, Named<VariablesGrid>(globals, "VariableList").ItemsSource);
        globals.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(window.OwnedWindows);
        window.Close();
    }

    [AvaloniaFact]
    public void Picker_tooltip_shows_selected_environment_name_and_help_text_on_next_line()
    {
        var (window, vm) = Shown();
        var picker = window.FindControl<ComboBox>("EnvironmentPicker")!;
        vm.Environments.Items.Add(new EnvironmentSet { Name = "Production" });

        Assert.Equal("Development\nActive environment: its variables fill {{name}} placeholders in the requests you send", ToolTip.GetTip(picker));

        picker.SelectedItem = vm.Environments.Items[1];
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Production\nActive environment: its variables fill {{name}} placeholders in the requests you send", ToolTip.GetTip(picker));

        Click(window.FindControl<Button>("NoEnvironmentButton")!);
        Assert.Equal("Active environment: its variables fill {{name}} placeholders in the requests you send", ToolTip.GetTip(picker));
        window.Close();
    }

    [AvaloniaFact]
    public void Set_default_button_and_context_menu_mark_and_clear_default_environment()
    {
        var (window, vm) = Shown();
        var dev = vm.Environments.Selected!;
        vm.Environments.EditCommand.Execute(dev);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var view = window.FindControl<EnvironmentsView>("EnvironmentsTabView")!;
        var setDefaultButton = Named<Button>(view, "SetDefaultEnvButton");
        var row = Named<ListBox>(view, "EnvironmentList").ContainerFromIndex(0)!;
        var badge = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Default");

        Assert.Equal("Set as default", setDefaultButton.Content);
        Assert.False(badge.IsVisible);

        Click(setDefaultButton);
        Assert.Same(dev, vm.Environments.DefaultEnvironment);
        Assert.Equal("Clear default", setDefaultButton.Content);
        Assert.True(badge.IsVisible);

        Click(setDefaultButton);
        Assert.Null(vm.Environments.DefaultEnvironment);
        Assert.Equal("Set as default", setDefaultButton.Content);
        Assert.False(badge.IsVisible);

        var setDefaultMenu = row.ContextMenu!.Items.OfType<MenuItem>().First();
        setDefaultMenu.Command!.Execute(setDefaultMenu.CommandParameter);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(dev, vm.Environments.DefaultEnvironment);
        Assert.True(badge.IsVisible);
        window.Close();
    }
}

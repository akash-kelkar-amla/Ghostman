using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>The sidebar environment picker says what it is and what is active, instead of a bare name or a blank box.</summary>
public class EnvironmentPickerTests
{
    [Fact]
    public void Picker_reads_No_environment_until_one_is_chosen() => UiHarness.InWindow((window, vm) =>
    {
        var hint = (TextBlock)window.FindName("NoEnvironmentHint");
        vm.Environments.Selected = null;
        UiHarness.Pump(window);
        Assert.Equal(Visibility.Visible, hint.Visibility);

        var env = new EnvironmentSet { Name = "Staging" };
        env.Vars.Add(new Variable { Key = "host", Value = "x" });
        vm.Environments.Items.Add(env);
        vm.Environments.Selected = env;
        UiHarness.Pump(window);
        Assert.Equal(Visibility.Collapsed, hint.Visibility);
    });

    [Fact]
    public void No_environment_button_clears_the_picker_and_hides_while_none_is_active() => UiHarness.InWindow((window, vm) =>
    {
        var none = (Button)window.FindName("NoEnvironmentButton");
        var env = new EnvironmentSet { Name = "QA" };
        vm.Environments.Items.Add(env);
        vm.Environments.Selected = env;
        UiHarness.Pump(window);
        Assert.Equal(Visibility.Visible, none.Visibility);

        none.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        UiHarness.Pump(window);

        Assert.Null(vm.Environments.Selected);
        Assert.Equal(Visibility.Collapsed, none.Visibility);
        Assert.Equal(Visibility.Visible, ((TextBlock)window.FindName("NoEnvironmentHint")).Visibility);
    });

    [Fact]
    public void Esc_closes_the_environments_dialog() => UiHarness.OnSta(() =>
    {
        var dialog = new Ghostman.Views.EnvironmentDialog(new Ghostman.ViewModels.EnvironmentsViewModel(new(), null))
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, ShowInTaskbar = false,
        };
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        dialog.Show();
        UiHarness.Pump(dialog);

        dialog.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!, 0, System.Windows.Input.Key.Escape)
        {
            RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent,
        });

        Assert.True(closed);
    });

    [Fact]
    public void The_window_asks_before_a_request_is_deleted() => UiHarness.InWindow((_, vm) =>
        Assert.NotNull(vm.Collections.ConfirmDeleteRequest));   // #47; the question itself is a MessageBox, tested in the view model

    [Fact]
    public void Picker_and_manage_button_explain_themselves() => UiHarness.InWindow((window, _) =>
    {
        var picker = (ComboBox)window.FindName("EnvironmentPicker");
        Assert.Equal("Active environment", AutomationProperties.GetName(picker));
        Assert.Contains("Manage environments", AutomationProperties.GetName((Button)window.FindName("EditEnvironmentButton")));
    });
}
